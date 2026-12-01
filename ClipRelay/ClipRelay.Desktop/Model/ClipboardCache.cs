using System.IO;

namespace ClipRelay.Desktop.Model
{
	internal sealed class ClipboardCache
	{
		private static readonly string DirectoryPath = Path.Combine(AppContext.BaseDirectory, "temp");
		private static readonly (string Suffix, string MediaType)[] Formats =
		[
			(".cliprelay.txt", "text/plain"),
			(".cliprelay.png", "image/png"),
			(".cliprelay.rich.json", ClipboardRichText.MediaType)
		];
		private readonly ILogger _logger;

		public ClipboardCache(ILogger logger)
		{
			_logger = logger;
		}

		public CachedClipboardFile? Find(string id)
		{
			ValidateId(id);
			foreach (var (suffix, mediaType) in Formats)
			{
				var path = Path.Combine(DirectoryPath, id + suffix);
				if (File.Exists(path))
				{
					return new CachedClipboardFile(path, mediaType);
				}
			}
			return null;
		}

		public async Task SaveAsync(string id, string? mediaType, byte[] content)
		{
			ValidateId(id);
			var (suffix, _) = Formats.FirstOrDefault(format => format.MediaType == mediaType);
			if (suffix is null)
			{
				throw new NotSupportedException("The clipboard API returned an unsupported content type.");
			}

			Directory.CreateDirectory(DirectoryPath);
			var temporaryPath = Path.Combine(DirectoryPath, $".cliprelay-{Guid.NewGuid():N}.tmp");
			try
			{
				await File.WriteAllBytesAsync(temporaryPath, content).ConfigureAwait(false);
				File.Move(temporaryPath, Path.Combine(DirectoryPath, id + suffix), overwrite: true);
			}
			finally
			{
				TryDelete(temporaryPath);
			}
		}

		public void RemoveMissingItems(IEnumerable<ClipboardItemSummary> items)
		{
			var ids = items.Select(item => item.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
			try
			{
				if (!Directory.Exists(DirectoryPath))
				{
					return;
				}

				foreach (var path in Directory.EnumerateFiles(DirectoryPath, "*.cliprelay.*"))
				{
					var name = Path.GetFileName(path);
					if (name.Length > 32 && Guid.TryParseExact(name[..32], "N", out _)
						&& Formats.Any(format => name[32..].Equals(format.Suffix, StringComparison.OrdinalIgnoreCase))
						&& !ids.Contains(name[..32]))
					{
						TryDelete(path);
					}
				}
			}
			catch (Exception e) when (e is IOException or UnauthorizedAccessException)
			{
				_logger.LogWarning(e, "Could not enumerate cached clipboard files.");
			}
		}

		private void TryDelete(string path)
		{
			try
			{
				File.Delete(path);
			}
			catch (Exception e) when (e is IOException or UnauthorizedAccessException)
			{
				_logger.LogWarning(e, "Could not delete cached clipboard file {Name}.", Path.GetFileName(path));
			}
		}

		private static void ValidateId(string id)
		{
			if (!Guid.TryParseExact(id, "N", out _))
			{
				throw new InvalidDataException("The clipboard item ID is invalid.");
			}
		}
	}

	internal sealed record CachedClipboardFile(string Path, string MediaType);
}
