using System.Text.Json.Serialization;

namespace ClipRelay
{
	public sealed record ClipboardRichText(string? Html, string? Rtf, string? PlainText)
	{
		public const string MediaType = "application/vnd.cliprelay.rich-text+json";

		[JsonIgnore]
		public bool HasFormatting => !string.IsNullOrEmpty(Html) || !string.IsNullOrEmpty(Rtf);
	}
}
