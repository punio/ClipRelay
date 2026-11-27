using System.IO;
using System.Net.Http;
using System.Net.Http.Json;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media.Imaging;
using HtmlAgilityPack;

namespace ClipRelay.Tray.Model
{
	public class MainModel
	{
		private const string ClipboardRoute = "api/clipboard";
		private const uint ClipboardBitmapFormat = 2;
		private const uint ClipboardUnicodeTextFormat = 13;
		private static readonly uint ClipboardHtmlFormat = (uint)DataFormats.GetDataFormat(DataFormats.Html).Id;
		private static readonly uint ClipboardRtfFormat = (uint)DataFormats.GetDataFormat(DataFormats.Rtf).Id;
		private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
		private readonly ILogger _logger;
		private readonly Func<CloudApiClient> _getCloudApiClient;
		private readonly ClipboardCache _cache;

		internal MainModel(ILogger<MainModel> logger, Func<CloudApiClient> getCloudApiClient)
		{
			_logger = logger;
			_getCloudApiClient = getCloudApiClient;
			_cache = new ClipboardCache(logger);
			_logger.LogDebug("Main model initialized.");
		}

		internal static bool HasClipboardContent()
		{
			return IsClipboardFormatAvailable(ClipboardBitmapFormat) || IsClipboardFormatAvailable(ClipboardUnicodeTextFormat)
				|| IsClipboardFormatAvailable(ClipboardHtmlFormat) || IsClipboardFormatAvailable(ClipboardRtfFormat);
		}

		public async Task<ClipboardItemSummary[]?> UploadClipboardAsync()
		{
			var upload = CreateUploadRequest();
			if (upload is null)
			{
				return null;
			}

			using var request = new HttpRequestMessage(HttpMethod.Post, ClipboardRoute)
			{
				Content = JsonContent.Create(upload)
			};
			using var response = await _getCloudApiClient().SendAsync(request).ConfigureAwait(false);
			return await ReadClipboardItemsAsync(response).ConfigureAwait(false);
		}

		public async Task<ClipboardItemSummary[]> GetClipboardItemsAsync()
		{
			using var request = new HttpRequestMessage(HttpMethod.Get, ClipboardRoute);
			using var response = await _getCloudApiClient().SendAsync(request).ConfigureAwait(false);
			return await ReadClipboardItemsAsync(response).ConfigureAwait(false);
		}

		private async Task<ClipboardItemSummary[]> ReadClipboardItemsAsync(HttpResponseMessage response)
		{
			response.EnsureSuccessStatusCode();
			var items = await response.Content.ReadFromJsonAsync<ClipboardItemSummary[]>().ConfigureAwait(false)
				?? throw new JsonException("The clipboard API must return a JSON array.");
			if (items.Any(item => item is null || !Guid.TryParseExact(item.Id, "N", out _)))
			{
				throw new JsonException("The clipboard API returned an invalid item.");
			}

			_cache.RemoveMissingItems(items);
			return items;
		}

		internal bool HasCachedItem(string id)
		{
			return _cache.Find(id) is not null;
		}

		public async Task DownloadClipboardItemAsync(string id)
		{
			if (HasCachedItem(id))
			{
				return;
			}

			using var request = new HttpRequestMessage(HttpMethod.Get, $"{ClipboardRoute}/{Uri.EscapeDataString(id)}");
			using var response = await _getCloudApiClient().SendAsync(request).ConfigureAwait(false);
			response.EnsureSuccessStatusCode();
			var content = await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
			if (content.Length == 0)
			{
				throw new InvalidDataException("The clipboard API returned an empty item.");
			}
			await _cache.SaveAsync(id, response.Content.Headers.ContentType?.MediaType, content).ConfigureAwait(false);
		}

		internal ClipboardPreview ReadPreview(string id)
		{
			var file = _cache.Find(id) ?? throw new FileNotFoundException();
			if (file.MediaType == "image/png")
			{
				using var stream = File.OpenRead(file.Path);
				return new ClipboardPreview(null, ReadImage(stream), false, false);
			}

			var isRichText = file.MediaType == ClipboardRichText.MediaType;
			var content = File.ReadAllBytes(file.Path);
			var text = isRichText ? GetPlainText(ReadRichText(content)) : StrictUtf8.GetString(content);
			return new ClipboardPreview(text.Length > 300 ? text[..300] + "…" : text, null, isRichText, text.Length > 0);
		}

		internal async Task CopyCachedItemAsync(string id, bool plainTextOnly)
		{
			var file = _cache.Find(id) ?? throw new FileNotFoundException();
			// Resume on the UI thread to access the clipboard.
			var content = await File.ReadAllBytesAsync(file.Path);
			switch (file.MediaType)
			{
				case "text/plain":
					Clipboard.SetText(StrictUtf8.GetString(content), TextDataFormat.UnicodeText);
					break;
				case ClipboardRichText.MediaType:
					var richText = ReadRichText(content);
					if (plainTextOnly)
					{
						var plainText = GetPlainText(richText);
						if (plainText.Length == 0)
						{
							throw new InvalidDataException("The clipboard item contains no plain text.");
						}
						Clipboard.SetText(plainText, TextDataFormat.UnicodeText);
					}
					else
					{
						SetRichTextClipboard(richText);
					}
					break;
				case "image/png":
					using (var stream = new MemoryStream(content, writable: false))
					{
						Clipboard.SetImage(ReadImage(stream));
					}
					break;
				default:
					throw new NotSupportedException("The clipboard API returned an unsupported content type.");
			}
		}

		private static UploadClipboardRequest? CreateUploadRequest()
		{
			var clipboard = Clipboard.GetDataObject();
			if (clipboard is null)
			{
				return null;
			}

			if (clipboard.TryGetData<BitmapSource>(DataFormats.Bitmap, autoConvert: true, out var image))
			{
				using var stream = new MemoryStream();
				var encoder = new PngBitmapEncoder();
				encoder.Frames.Add(BitmapFrame.Create(image));
				encoder.Save(stream);
				return new UploadClipboardRequest(stream.ToArray(), ClipboardDataType.Image);
			}

			clipboard.TryGetData<string>(DataFormats.UnicodeText, autoConvert: true, out var text);
			clipboard.TryGetData<string>(DataFormats.Html, autoConvert: false, out var html);
			clipboard.TryGetData<string>(DataFormats.Rtf, autoConvert: false, out var rtf);

			var richText = new ClipboardRichText(html, rtf, text);
			if (richText.HasFormatting)
			{
				return new UploadClipboardRequest(JsonSerializer.SerializeToUtf8Bytes(richText, JsonSerializerOptions.Web), ClipboardDataType.RichText);
			}

			return !string.IsNullOrEmpty(text)
				? new UploadClipboardRequest(Encoding.UTF8.GetBytes(text), ClipboardDataType.PlainText)
				: null;
		}

		private static BitmapImage ReadImage(Stream stream)
		{
			var image = new BitmapImage();
			image.BeginInit();
			image.CacheOption = BitmapCacheOption.OnLoad;
			image.CreateOptions = BitmapCreateOptions.PreservePixelFormat;
			image.StreamSource = stream;
			image.EndInit();
			image.Freeze();
			return image;
		}

		private static ClipboardRichText ReadRichText(byte[] content)
		{
			var richText = JsonSerializer.Deserialize<ClipboardRichText>(content, JsonSerializerOptions.Web);
			if (richText is not { HasFormatting: true })
			{
				throw new InvalidDataException("The clipboard item contains no rich text.");
			}
			return richText;
		}

		private static string GetPlainText(ClipboardRichText richText)
		{
			if (!string.IsNullOrEmpty(richText.PlainText))
			{
				return richText.PlainText;
			}
			if (!string.IsNullOrEmpty(richText.Html))
			{
				var fragment = GetHtmlFragment(richText.Html);
				var document = new HtmlDocument();
				document.LoadHtml(fragment);
				foreach (var node in document.DocumentNode.SelectNodes("//head|//script|//style|//template|//noscript") ?? Enumerable.Empty<HtmlNode>())
				{
					node.Remove();
				}
				foreach (var node in document.DocumentNode.SelectNodes("//br|//p|//div|//li|//tr|//td|//th") ?? Enumerable.Empty<HtmlNode>())
				{
					node.AppendChild(document.CreateTextNode(node.Name is "td" or "th" ? "\t" : "\n"));
				}
				var text = System.Net.WebUtility.HtmlDecode(document.DocumentNode.InnerText).Trim();
				if (text.Length > 0)
				{
					return text;
				}
			}
			if (!string.IsNullOrEmpty(richText.Rtf))
			{
				var document = new FlowDocument(new Paragraph());
				var range = new TextRange(document.ContentStart, document.ContentEnd);
				var encoding = CodePagesEncodingProvider.Instance.GetEncoding(0) ?? Encoding.UTF8;
				using var stream = new MemoryStream(encoding.GetBytes(richText.Rtf), writable: false);
				range.Load(stream, DataFormats.Rtf);
				return range.Text.TrimEnd('\r', '\n');
			}
			return string.Empty;
		}

		private static string GetHtmlFragment(string html)
		{
			var header = html[..Math.Min(html.Length, 4096)];
			var start = Regex.Match(header, @"(?im)^StartFragment:[ \t]*(\d+)");
			var end = Regex.Match(header, @"(?im)^EndFragment:[ \t]*(\d+)");
			if (int.TryParse(start.Groups[1].Value, out var startOffset) && int.TryParse(end.Groups[1].Value, out var endOffset))
			{
				var bytes = Encoding.UTF8.GetBytes(html);
				if (startOffset <= endOffset && endOffset <= bytes.Length)
				{
					return Encoding.UTF8.GetString(bytes.AsSpan(startOffset, endOffset - startOffset));
				}
			}

			var startTag = html.IndexOf('<');
			return startTag >= 0 ? html[startTag..] : html;
		}

		private static void SetRichTextClipboard(ClipboardRichText richText)
		{
			var clipboard = new DataObject();
			if (!string.IsNullOrEmpty(richText.Rtf))
			{
				clipboard.SetData(DataFormats.Rtf, richText.Rtf, autoConvert: false);
			}
			if (!string.IsNullOrEmpty(richText.Html))
			{
				clipboard.SetData(DataFormats.Html, richText.Html, autoConvert: false);
			}
			if (!string.IsNullOrEmpty(richText.PlainText))
			{
				clipboard.SetText(richText.PlainText, TextDataFormat.UnicodeText);
			}
			Clipboard.SetDataObject(clipboard, copy: true);
		}

		[DllImport("user32.dll", ExactSpelling = true)]
		[return: MarshalAs(UnmanagedType.Bool)]
		private static extern bool IsClipboardFormatAvailable(uint format);
	}

	public sealed record ClipboardPreview(string? Text, BitmapSource? Image, bool IsRichText, bool CanCopyAsPlainText);
}
