using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using ClipRelay.Desktop.Model;

namespace ClipRelay.Drive.Model
{
	internal sealed class ClipboardFileStore : IClipboardStore, IDisposable
	{
		private const string SharedFolderPathKey = "Drive:SharedFolderPath";
		private const string DeviceNameKey = "Drive:DeviceName";
		private const string EncryptionKey = "Drive:ContentEncryptionKey";
		private const string MaxClipboardItemsKey = "Drive:MaxClipboardItems";
		private readonly IConfiguration _configuration;
		private readonly ILogger<ClipboardFileStore> _logger;
		private readonly RcloneClipboardDownloader _downloader;
		private readonly string? _folderPath;
		private readonly SemaphoreSlim _writeGate = new(1);
		private ClipboardItemSummary[] _lastListedItems = [];

		public ClipboardFileStore(IConfiguration configuration, RcloneClipboardDownloader downloader, ILogger<ClipboardFileStore> logger)
		{
			_configuration = configuration;
			_logger = logger;
			_downloader = downloader;

			var configuredPath = configuration[SharedFolderPathKey]?.Trim();
			if (string.IsNullOrEmpty(configuredPath))
			{
				return;
			}

			try
			{
				_folderPath = Path.GetFullPath(configuredPath, AppContext.BaseDirectory);
			}
			catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
			{
				logger.LogWarning(e, "Invalid shared folder path in {SettingKey}.", SharedFolderPathKey);
				return;
			}

			if (!Directory.Exists(_folderPath))
			{
				logger.LogWarning("Shared folder does not exist or cannot be accessed: {SharedFolderPath}", _folderPath);
			}
		}

		public async Task<(ClipboardItemSummary[] Items, bool CanPruneCache)> UploadAsync(UploadClipboardRequest upload)
		{
			var elapsed = Stopwatch.StartNew();
			_logger.LogInformation("Saving clipboard item locally ({DataType}, {ByteCount} bytes).", upload.DataType, upload.Content?.Length ?? 0);
			try
			{
				var saved = await SaveAsync(GetFolderPath(), upload).ConfigureAwait(false);
				var items = Volatile.Read(ref _lastListedItems)
					.Where(item => !string.Equals(item.DeviceName, saved.DeviceName, StringComparison.OrdinalIgnoreCase))
					.Concat(saved.Index.Items);
				_logger.LogInformation("Local clipboard save finished in {ElapsedMilliseconds} ms.", elapsed.ElapsedMilliseconds);
				return (OrderItems(items), false);
			}
			catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException
				or CryptographicException or ArgumentException or OperationCanceledException)
			{
				_logger.LogWarning(e, "Local clipboard save failed after {ElapsedMilliseconds} ms.", elapsed.ElapsedMilliseconds);
				throw;
			}
		}

		public async Task<ClipboardItemSummary[]> ListAsync()
		{
			var items = OrderItems(await ReadRemoteItemsAsync().ConfigureAwait(false));
			Volatile.Write(ref _lastListedItems, items);
			return items;
		}

		public async Task<(byte[] Content, string? MediaType)> DownloadAsync(ClipboardItemSummary item)
		{
			if (!Guid.TryParseExact(item.Id, "N", out _))
			{
				throw new InvalidDataException("The clipboard item ID is invalid.");
			}

			var mediaType = item.DataType switch
			{
				ClipboardDataType.PlainText => "text/plain",
				ClipboardDataType.Image => "image/png",
				ClipboardDataType.RichText => ClipboardRichText.MediaType,
				_ => throw new NotSupportedException("The clipboard item uses an unsupported data type.")
			};
			var encrypted = await _downloader.DownloadItemAsync(item.Id).ConfigureAwait(false);
			_logger.LogInformation("Decrypting clipboard item {ClipboardItemId} ({DataType}).", item.Id, item.DataType);
			try
			{
				var content = ClipboardContentEncryption.Decrypt(encrypted, item.Id, _configuration[EncryptionKey], EncryptionKey);
				_logger.LogInformation("Decrypted clipboard item {ClipboardItemId} ({ByteCount} bytes).", item.Id, content.Length);
				return (content, mediaType);
			}
			catch (Exception e) when (e is CryptographicException or InvalidDataException or InvalidOperationException)
			{
				_logger.LogWarning(e, "Could not decrypt clipboard item {ClipboardItemId}.", item.Id);
				throw;
			}
		}

		private string GetFolderPath()
		{
			return _folderPath ?? throw new InvalidOperationException($"{SharedFolderPathKey} に有効な共有フォルダーを指定してください。");
		}

		private async Task<IReadOnlyList<ClipboardItemSummary>> ReadRemoteItemsAsync()
		{
			var indexes = await _downloader.DownloadIndexesAsync().ConfigureAwait(false);
			var items = new List<ClipboardItemSummary>();
			foreach (var index in indexes)
			{
				try
				{
					items.AddRange(ParseIndex(index.Content).Items);
				}
				catch (JsonException e)
				{
					_logger.LogWarning(e, "Could not read downloaded clipboard index {IndexFileName}.", index.Name);
					throw;
				}
			}
			_logger.LogInformation("Read {ItemCount} clipboard entries from downloaded indexes.", items.Count);
			return items;
		}

		private static ClipboardItemSummary[] OrderItems(IEnumerable<ClipboardItemSummary> items)
		{
			return items.OrderByDescending(item => item.UploadedAt)
				.DistinctBy(item => item.Id, StringComparer.OrdinalIgnoreCase).ToArray();
		}

		private async Task<(string DeviceName, ClipboardIndexDocument Index)> SaveAsync(
			string folderPath, UploadClipboardRequest request, CancellationToken cancellationToken = default)
		{
			ArgumentNullException.ThrowIfNull(request);
			if (request.Content is not { Length: > 0 } || request.DataType == ClipboardDataType.Unknown || !Enum.IsDefined(request.DataType))
			{
				throw new ArgumentException("保存するクリップボードデータまたは種類が無効です。", nameof(request));
			}

			var deviceName = _configuration[DeviceNameKey]?.Trim();
			if (string.IsNullOrEmpty(deviceName))
			{
				deviceName = Environment.MachineName;
			}
			if (deviceName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || deviceName.EndsWith('.')
				|| Regex.IsMatch(deviceName.Split('.')[0].TrimEnd(), @"\A(CON|PRN|AUX|NUL|CONIN\$|CONOUT\$|(?:COM|LPT)[1-9¹²³])\z",
					RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
			{
				throw new InvalidOperationException($"{DeviceNameKey} には Windows のファイル名に使える端末名を指定してください。");
			}

			var maxItems = GetMaxClipboardItems();
			var id = Guid.NewGuid().ToString("N");
			var elapsed = Stopwatch.StartNew();
			var encryptedContent = ClipboardContentEncryption.Encrypt(request.Content, id, _configuration[EncryptionKey], EncryptionKey);
			_logger.LogInformation("Encrypted clipboard item {ClipboardItemId} in {ElapsedMilliseconds} ms.", id, elapsed.ElapsedMilliseconds);
			var indexPath = Path.Combine(folderPath, deviceName + ".json");
			var contentPath = Path.Combine(folderPath, id);

			await _writeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
			try
			{
				ClipboardIndexDocument index;
				try
				{
					elapsed.Restart();
					index = await ReadIndexAsync(indexPath, cancellationToken).ConfigureAwait(false);
					_logger.LogInformation("Read local clipboard index {IndexFileName} in {ElapsedMilliseconds} ms.",
						Path.GetFileName(indexPath), elapsed.ElapsedMilliseconds);
				}
				catch (FileNotFoundException)
				{
					index = new ClipboardIndexDocument([], []);
				}
				catch (JsonException e)
				{
					throw new InvalidOperationException("この端末のインデックスを読み取れなかったため、保存できませんでした。", e);
				}
				var item = new ClipboardItemSummary(id, deviceName, DateTimeOffset.UtcNow, request.DataType);
				var updatedIndex = index.AddItem(item, maxItems);

				elapsed.Restart();
				await WriteAtomicallyAsync(contentPath, encryptedContent, overwrite: false, cancellationToken).ConfigureAwait(false);
				_logger.LogInformation("Wrote encrypted clipboard item {ClipboardItemId} in {ElapsedMilliseconds} ms.", id, elapsed.ElapsedMilliseconds);
				try
				{
					elapsed.Restart();
					await WriteIndexAsync(indexPath, updatedIndex, cancellationToken).ConfigureAwait(false);
					_logger.LogInformation("Wrote clipboard index {IndexFileName} in {ElapsedMilliseconds} ms.",
						Path.GetFileName(indexPath), elapsed.ElapsedMilliseconds);
				}
				catch
				{
					TryDeleteFile(contentPath);
					throw;
				}

				await DeleteExpiredFilesAsync(folderPath, indexPath, updatedIndex).ConfigureAwait(false);
				return (deviceName, updatedIndex);
			}
			finally
			{
				_writeGate.Release();
			}
		}

		private int GetMaxClipboardItems()
		{
			var configuredValue = _configuration[MaxClipboardItemsKey];
			if (string.IsNullOrWhiteSpace(configuredValue))
			{
				return int.MaxValue;
			}
			if (!int.TryParse(configuredValue, NumberStyles.Integer, CultureInfo.InvariantCulture, out var maxItems) || maxItems < 1)
			{
				throw new InvalidOperationException($"{MaxClipboardItemsKey} に1以上の整数を設定してください。");
			}
			return maxItems;
		}

		private async Task DeleteExpiredFilesAsync(string folderPath, string indexPath, ClipboardIndexDocument index)
		{
			if (index.PendingDeletionIds.Length == 0)
			{
				return;
			}

			var retainedIds = index.Items.Select(item => item.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
			var pendingIds = index.PendingDeletionIds
				.Where(id => !retainedIds.Contains(id) && !TryDeleteFile(Path.Combine(folderPath, id))).ToArray();
			if (pendingIds.Length == index.PendingDeletionIds.Length)
			{
				return;
			}

			try
			{
				await WriteIndexAsync(indexPath, index with { PendingDeletionIds = pendingIds }, CancellationToken.None).ConfigureAwait(false);
			}
			catch (Exception e) when (e is IOException or UnauthorizedAccessException)
			{
				_logger.LogWarning(e, "Could not update pending clipboard file deletions.");
			}
		}

		private Task WriteIndexAsync(string path, ClipboardIndexDocument index, CancellationToken cancellationToken)
		{
			var json = JsonSerializer.SerializeToUtf8Bytes(index, JsonSerializerOptions.Web);
			return WriteAtomicallyAsync(path, json, overwrite: true, cancellationToken);
		}

		public void Dispose()
		{
			_writeGate.Dispose();
		}

		private static async Task<ClipboardIndexDocument> ReadIndexAsync(string path, CancellationToken cancellationToken)
		{
			var json = await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
			return ParseIndex(json);
		}

		private static ClipboardIndexDocument ParseIndex(byte[] json)
		{
			var document = JsonSerializer.Deserialize<ClipboardIndexDocument>(json, JsonSerializerOptions.Web);
			if (document?.Items is null || document.PendingDeletionIds is null
				|| document.PendingDeletionIds.Any(id => !Guid.TryParseExact(id, "N", out _))
				|| document.Items.Any(item => item is null || !Guid.TryParseExact(item.Id, "N", out _)
					|| item.DataType == ClipboardDataType.Unknown || !Enum.IsDefined(item.DataType)))
			{
				throw new JsonException("クリップボードのインデックスファイルが不正です。");
			}
			return document;
		}

		private async Task WriteAtomicallyAsync(string path, byte[] content, bool overwrite, CancellationToken cancellationToken)
		{
			var temporaryPath = Path.Combine(Path.GetDirectoryName(path)!, $".cliprelay-{Guid.NewGuid():N}.tmp");
			try
			{
				await using (var stream = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.Asynchronous))
				{
					await stream.WriteAsync(content, cancellationToken).ConfigureAwait(false);
				}
				cancellationToken.ThrowIfCancellationRequested();
				File.Move(temporaryPath, path, overwrite);
			}
			catch (Exception e) when (e is IOException or UnauthorizedAccessException)
			{
				_logger.LogWarning(e, "Could not write clipboard file {FileName}.", Path.GetFileName(path));
				throw;
			}
			finally
			{
				TryDeleteFile(temporaryPath);
			}
		}

		private bool TryDeleteFile(string path)
		{
			try
			{
				File.Delete(path);
				return true;
			}
			catch (Exception e) when (e is IOException or UnauthorizedAccessException)
			{
				_logger.LogWarning(e, "Could not delete clipboard file {Path}.", path);
				return false;
			}
		}
	}
}
