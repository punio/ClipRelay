using System.Text.Json.Serialization;

namespace ClipRelay
{
	[JsonConverter(typeof(JsonStringEnumConverter<ClipboardDataType>))]
	public enum ClipboardDataType
	{
		Unknown = 0,
		PlainText = 1,
		Image = 2,
		RichText = 3
	}
}
