namespace ClipRelay.Desktop.Model
{
	internal interface IClipboardStore
	{
		Task<(ClipboardItemSummary[] Items, bool CanPruneCache)> UploadAsync(UploadClipboardRequest upload);
		Task<ClipboardItemSummary[]> ListAsync();
		Task<(byte[] Content, string? MediaType)> DownloadAsync(ClipboardItemSummary item);
	}
}
