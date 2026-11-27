namespace ClipRelay
{
	public sealed record UploadClipboardRequest(byte[] Content, ClipboardDataType DataType);
}
