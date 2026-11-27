namespace ClipRelay
{
	public sealed record ClipboardItemSummary(string Id, string DeviceName, DateTimeOffset UploadedAt, ClipboardDataType DataType);
}
