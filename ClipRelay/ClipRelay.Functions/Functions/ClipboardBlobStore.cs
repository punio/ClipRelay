using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Azure;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using ClipRelay.Functions.Model;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace ClipRelay.Functions.Functions
{
	public sealed class ClipboardBlobStore
	{
		private const string ContainerName = "cliprelay";
		private const string IndexBlobName = "index.json";
		private const int MaxIndexWriteAttempts = 8;
		private const string DeviceNameMetadata = "deviceName";
		private const string DataTypeMetadata = "dataType";
		private const string EncryptionMetadata = "encryption";
		private const string EncryptionFormat = "aes-gcm-v1";
		private const int EncryptionKeySize = 32;
		private const int EncryptionNonceSize = 12;
		private const int EncryptionTagSize = 16;
		private readonly BlobContainerClient _container;
		private readonly BlobClient _indexBlob;
		private readonly IConfigurationSection _settings;
		private readonly ILogger<ClipboardBlobStore> _logger;

		public ClipboardBlobStore(BlobServiceClient blobServiceClient, IConfiguration configuration, ILogger<ClipboardBlobStore> logger)
		{
			_container = blobServiceClient.GetBlobContainerClient(ContainerName);
			_indexBlob = _container.GetBlobClient(IndexBlobName);
			_settings = configuration.GetSection(Constants.SectionName);
			_logger = logger;
		}

		public async Task<IReadOnlyList<ClipboardItemSummary>> UploadAsync(byte[] content, ClipboardDataType dataType, string deviceName, CancellationToken cancellationToken)
		{
			var maxItems = GetMaxClipboardItems();
			var id = Guid.NewGuid().ToString("N");
			var encryptedContent = EncryptContent(content, id);
			var index = await GetOrCreateIndexAsync(cancellationToken);
			var blob = _container.GetBlobClient(id);
			var result = await blob.UploadAsync(BinaryData.FromBytes(encryptedContent), new BlobUploadOptions
			{
				Conditions = new BlobRequestConditions { IfNoneMatch = ETag.All },
				HttpHeaders = new BlobHttpHeaders { ContentType = "application/octet-stream" },
				Metadata = new Dictionary<string, string>
				{
					[EncryptionMetadata] = EncryptionFormat
				}
			}, cancellationToken);

			var item = new ClipboardItemSummary(id, deviceName, result.Value.LastModified, dataType);
			try
			{
				index = await AddToIndexAsync(index, item, blob, maxItems, cancellationToken);
			}
			catch
			{
				var resolvedIndex = await ResolveFailedIndexWriteAsync(blob, result.Value.ETag);
				if (resolvedIndex is null)
				{
					throw;
				}
				index = resolvedIndex;
			}

			await DeleteExpiredBlobsAsync(index);
			return GetOrderedItems(index);
		}

		public async Task<IReadOnlyList<ClipboardItemSummary>> ListAsync(CancellationToken cancellationToken)
		{
			var index = await GetOrCreateIndexAsync(cancellationToken);
			return GetOrderedItems(index);
		}

		private static ClipboardItemSummary[] GetOrderedItems(ClipboardIndex index)
		{
			return index.Document.Items.Reverse().OrderByDescending(item => item.UploadedAt).ToArray();
		}

		public async Task<(byte[] Content, ClipboardDataType DataType)?> DownloadAsync(string id, CancellationToken cancellationToken)
		{
			var index = await GetOrCreateIndexAsync(cancellationToken);
			var item = index.Document.Items.FirstOrDefault(item => item.Id == id);
			if (item is null)
			{
				return null;
			}

			BlobDownloadResult result;
			try
			{
				result = (await _container.GetBlobClient(item.Id).DownloadContentAsync(cancellationToken)).Value;
			}
			catch (RequestFailedException e) when (e.ErrorCode == BlobErrorCode.BlobNotFound)
			{
				return null;
			}

			if (!result.Details.Metadata.TryGetValue(EncryptionMetadata, out var encryption))
			{
				if (!result.Details.Metadata.ContainsKey(DeviceNameMetadata))
				{
					throw new InvalidDataException("The clipboard blob is missing its encryption metadata.");
				}
				return (result.Content.ToArray(), item.DataType);
			}
			if (encryption != EncryptionFormat)
			{
				throw new InvalidDataException("The clipboard blob uses an unsupported encryption format.");
			}

			return (DecryptContent(result.Content.ToMemory().Span, item.Id), item.DataType);
		}

		private int GetMaxClipboardItems()
		{
			var configuredValue = _settings[Constants.MaxClipboardItems];
			if (string.IsNullOrWhiteSpace(configuredValue))
			{
				return int.MaxValue;
			}
			if (!int.TryParse(configuredValue, CultureInfo.InvariantCulture, out var maxItems) || maxItems < 1)
			{
				throw new InvalidOperationException($"{Constants.SectionName}__{Constants.MaxClipboardItems} に1以上の整数を設定してください。");
			}
			return maxItems;
		}

		private async Task<ClipboardIndex> GetOrCreateIndexAsync(CancellationToken cancellationToken)
		{
			try
			{
				return await ReadIndexAsync(cancellationToken);
			}
			catch (RequestFailedException e) when (e.ErrorCode == BlobErrorCode.BlobNotFound)
			{
				var items = await ReadLegacyItemsAsync(cancellationToken);
				var document = new ClipboardIndexDocument(items, []);
				try
				{
					var result = await WriteIndexAsync(document, new BlobRequestConditions { IfNoneMatch = ETag.All }, cancellationToken);
					return new ClipboardIndex(document, result.Value.ETag);
				}
				catch (RequestFailedException createError) when (createError.Status == 412 || createError.ErrorCode == BlobErrorCode.BlobAlreadyExists)
				{
					return await ReadIndexAsync(cancellationToken);
				}
			}
		}

		private async Task<ClipboardIndex> ReadIndexAsync(CancellationToken cancellationToken)
		{
			var result = await _indexBlob.DownloadContentAsync(cancellationToken);
			using var json = JsonDocument.Parse(result.Value.Content.ToMemory());
			var document = json.RootElement.ValueKind == JsonValueKind.Array
				? new ClipboardIndexDocument(json.RootElement.Deserialize<ClipboardItemSummary[]>(JsonSerializerOptions.Web)!, [])
				: json.RootElement.Deserialize<ClipboardIndexDocument>(JsonSerializerOptions.Web);
			if (document?.Items is null || document.PendingDeletionIds is null)
			{
				throw new JsonException("The clipboard index must contain a list of items and pending deletions.");
			}
			return new ClipboardIndex(document, result.Value.Details.ETag);
		}

		private Task<Response<BlobContentInfo>> WriteIndexAsync(ClipboardIndexDocument document, BlobRequestConditions conditions, CancellationToken cancellationToken)
		{
			return _indexBlob.UploadAsync(BinaryData.FromObjectAsJson(document, JsonSerializerOptions.Web), new BlobUploadOptions
			{
				Conditions = conditions,
				HttpHeaders = new BlobHttpHeaders { ContentType = "application/json", CacheControl = "no-store" }
			}, cancellationToken);
		}

		private async Task<ClipboardIndex> AddToIndexAsync(ClipboardIndex index, ClipboardItemSummary item, BlobClient blob, int maxItems, CancellationToken cancellationToken)
		{
			for (var attempt = 1; ; attempt++)
			{
				if (index.Document.Contains(item.Id) || (attempt > 1 && !(await blob.ExistsAsync(cancellationToken)).Value))
				{
					return index;
				}

				var document = AddItem(index.Document, item, maxItems);
				try
				{
					var result = await WriteIndexAsync(document, new BlobRequestConditions { IfMatch = index.ETag }, cancellationToken);
					return new ClipboardIndex(document, result.Value.ETag);
				}
				catch (RequestFailedException e) when (e.Status == 412 && attempt < MaxIndexWriteAttempts)
				{
					await Task.Delay(Random.Shared.Next(15, 65), cancellationToken);
					index = await ReadIndexAsync(cancellationToken);
				}
			}
		}

		private static ClipboardIndexDocument AddItem(ClipboardIndexDocument document, ClipboardItemSummary item, int maxItems)
		{
			var items = document.Items.Append(item).ToArray();
			if (items.Length <= maxItems)
			{
				return document with { Items = items };
			}

			// Stable sorting keeps the order of insertion for items with the same timestamp.
			var expiredIds = items.OrderBy(existing => existing.UploadedAt)
				.Take(items.Length - maxItems).Select(existing => existing.Id).ToHashSet(StringComparer.Ordinal);
			return new ClipboardIndexDocument(
				items.Where(existing => !expiredIds.Contains(existing.Id)).ToArray(),
				document.PendingDeletionIds.Concat(expiredIds).ToArray());
		}

		private async Task<ClipboardIndex?> ResolveFailedIndexWriteAsync(BlobClient blob, ETag bodyETag)
		{
			using var cleanupTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
			var cancellationToken = cleanupTimeout.Token;
			try
			{
				var index = await ReadIndexAsync(cancellationToken);
				if (index.Document.Contains(blob.Name))
				{
					return index;
				}

				// Advance the ETag before deleting the body so any pending index write cannot publish it.
				await WriteIndexAsync(index.Document, new BlobRequestConditions { IfMatch = index.ETag }, cancellationToken);
				await blob.DeleteIfExistsAsync(conditions: new BlobRequestConditions { IfMatch = bodyETag }, cancellationToken: cancellationToken);
			}
			catch (Exception e)
			{
				_logger.LogWarning(e, "Could not resolve an incomplete clipboard upload for blob {BlobId}.", blob.Name);
			}

			return null;
		}

		private async Task DeleteExpiredBlobsAsync(ClipboardIndex index)
		{
			if (index.Document.PendingDeletionIds.Length == 0)
			{
				return;
			}

			var deletedIds = new HashSet<string>(StringComparer.Ordinal);
			using var deletionTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
			foreach (var id in index.Document.PendingDeletionIds)
			{
				if (deletionTimeout.IsCancellationRequested)
				{
					break;
				}
				if (!Guid.TryParseExact(id, "N", out _))
				{
					continue;
				}

				try
				{
					await _container.DeleteBlobIfExistsAsync(id, cancellationToken: deletionTimeout.Token);
					deletedIds.Add(id);
				}
				catch (Exception e) when (e is RequestFailedException or OperationCanceledException)
				{
					_logger.LogWarning(e, "Could not delete expired clipboard blob {BlobId}.", id);
				}
			}

			if (deletedIds.Count > 0)
			{
				using var updateTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
				try
				{
					await RemoveDeletedIdsAsync(index, deletedIds, updateTimeout.Token);
				}
				catch (Exception e) when (e is RequestFailedException or OperationCanceledException or JsonException)
				{
					_logger.LogWarning(e, "Could not update pending clipboard blob deletions.");
				}
			}
		}

		private async Task RemoveDeletedIdsAsync(ClipboardIndex index, HashSet<string> deletedIds, CancellationToken cancellationToken)
		{
			for (var attempt = 1; ; attempt++)
			{
				var pendingIds = index.Document.PendingDeletionIds.Where(id => !deletedIds.Contains(id)).ToArray();
				if (pendingIds.Length == index.Document.PendingDeletionIds.Length)
				{
					return;
				}

				var document = index.Document with { PendingDeletionIds = pendingIds };
				try
				{
					await WriteIndexAsync(document, new BlobRequestConditions { IfMatch = index.ETag }, cancellationToken);
					return;
				}
				catch (RequestFailedException e) when (e.Status == 412 && attempt < MaxIndexWriteAttempts)
				{
					await Task.Delay(Random.Shared.Next(15, 65), cancellationToken);
					index = await ReadIndexAsync(cancellationToken);
				}
			}
		}

		private async Task<IReadOnlyList<ClipboardItemSummary>> ReadLegacyItemsAsync(CancellationToken cancellationToken)
		{
			var items = new List<ClipboardItemSummary>();
			await foreach (var blob in _container.GetBlobsAsync(new GetBlobsOptions { Traits = BlobTraits.Metadata }, cancellationToken))
			{
				if (!Guid.TryParseExact(blob.Name, "N", out _) || !blob.Metadata.TryGetValue(DeviceNameMetadata, out var encodedName)
					|| (blob.Properties.CreatedOn ?? blob.Properties.LastModified) is not { } uploadedAt)
				{
					continue;
				}

				try
				{
					var deviceName = Encoding.UTF8.GetString(Convert.FromBase64String(encodedName));
					var dataType = blob.Metadata.TryGetValue(DataTypeMetadata, out var storedDataType)
						&& Enum.TryParse<ClipboardDataType>(storedDataType, out var parsedDataType) && Enum.IsDefined(parsedDataType)
						? parsedDataType
						: ClipboardDataType.Unknown;
					items.Add(new ClipboardItemSummary(blob.Name, deviceName, uploadedAt, dataType));
				}
				catch (FormatException)
				{
					// Ignore blobs without valid ClipRelay metadata.
				}
			}

			return items;
		}

		private byte[] EncryptContent(ReadOnlySpan<byte> content, string blobId)
		{
			using var aes = CreateContentCipher();
			// aes-gcm-v1 stores nonce, tag, and ciphertext. The blob ID is authenticated as ASCII.
			var encrypted = new byte[checked(EncryptionNonceSize + EncryptionTagSize + content.Length)];
			var nonce = encrypted.AsSpan(0, EncryptionNonceSize);
			var tag = encrypted.AsSpan(EncryptionNonceSize, EncryptionTagSize);
			var ciphertext = encrypted.AsSpan(EncryptionNonceSize + EncryptionTagSize);
			RandomNumberGenerator.Fill(nonce);
			aes.Encrypt(nonce, content, ciphertext, tag, Encoding.ASCII.GetBytes(blobId));
			return encrypted;
		}

		private byte[] DecryptContent(ReadOnlySpan<byte> encrypted, string blobId)
		{
			if (encrypted.Length <= EncryptionNonceSize + EncryptionTagSize)
			{
				throw new InvalidDataException("The encrypted clipboard blob is incomplete.");
			}

			var nonce = encrypted[..EncryptionNonceSize];
			var tag = encrypted.Slice(EncryptionNonceSize, EncryptionTagSize);
			var ciphertext = encrypted[(EncryptionNonceSize + EncryptionTagSize)..];
			using var aes = CreateContentCipher();
			var content = new byte[ciphertext.Length];
			aes.Decrypt(nonce, ciphertext, tag, content, Encoding.ASCII.GetBytes(blobId));
			return content;
		}

		private AesGcm CreateContentCipher()
		{
			Span<byte> key = stackalloc byte[EncryptionKeySize];
			try
			{
				var configuredKey = _settings[Constants.ContentEncryptionKey];
				if (configuredKey is null || !Convert.TryFromBase64String(configuredKey, key, out var keySize) || keySize != key.Length)
				{
					throw new InvalidOperationException($"{Constants.SectionName}__{Constants.ContentEncryptionKey} に Base64 でエンコードした 32 バイトの暗号化キーを設定してください。");
				}

				return new AesGcm(key, EncryptionTagSize);
			}
			finally
			{
				CryptographicOperations.ZeroMemory(key);
			}
		}

		private sealed record ClipboardIndex(ClipboardIndexDocument Document, ETag ETag);

		private sealed record ClipboardIndexDocument(IReadOnlyList<ClipboardItemSummary> Items, string[] PendingDeletionIds)
		{
			public bool Contains(string id)
			{
				return Items.Any(item => item.Id == id) || PendingDeletionIds.Contains(id, StringComparer.Ordinal);
			}
		}
	}
}
