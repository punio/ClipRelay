using System.IO;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using ClipRelay.Desktop.Model;

namespace ClipRelay.Tray.Model
{
	internal sealed class CloudClipboardStore(Func<CloudApiClient> getCloudApiClient) : IClipboardStore
	{
		private const string ClipboardRoute = "api/clipboard";

		public async Task<(ClipboardItemSummary[] Items, bool CanPruneCache)> UploadAsync(UploadClipboardRequest upload)
		{
			using var request = new HttpRequestMessage(HttpMethod.Post, ClipboardRoute)
			{
				Content = JsonContent.Create(upload)
			};
			using var response = await getCloudApiClient().SendAsync(request).ConfigureAwait(false);
			return (await ReadClipboardItemsAsync(response).ConfigureAwait(false), true);
		}

		public async Task<ClipboardItemSummary[]> ListAsync()
		{
			using var request = new HttpRequestMessage(HttpMethod.Get, ClipboardRoute);
			using var response = await getCloudApiClient().SendAsync(request).ConfigureAwait(false);
			return await ReadClipboardItemsAsync(response).ConfigureAwait(false);
		}

		public async Task<(byte[] Content, string? MediaType)> DownloadAsync(ClipboardItemSummary item)
		{
			using var request = new HttpRequestMessage(HttpMethod.Get, $"{ClipboardRoute}/{Uri.EscapeDataString(item.Id)}");
			using var response = await getCloudApiClient().SendAsync(request).ConfigureAwait(false);
			response.EnsureSuccessStatusCode();
			var content = await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
			if (content.Length == 0)
			{
				throw new InvalidDataException("The clipboard API returned an empty item.");
			}
			return (content, response.Content.Headers.ContentType?.MediaType);
		}

		private static async Task<ClipboardItemSummary[]> ReadClipboardItemsAsync(HttpResponseMessage response)
		{
			response.EnsureSuccessStatusCode();
			var items = await response.Content.ReadFromJsonAsync<ClipboardItemSummary[]>().ConfigureAwait(false)
				?? throw new JsonException("The clipboard API must return a JSON array.");
			if (items.Any(item => item is null || !Guid.TryParseExact(item.Id, "N", out _)))
			{
				throw new JsonException("The clipboard API returned an invalid item.");
			}
			return items;
		}
	}
}
