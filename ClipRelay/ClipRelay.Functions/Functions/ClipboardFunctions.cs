using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Azure.Functions.Worker;

namespace ClipRelay.Functions.Functions
{
	public sealed class ClipboardFunctions
	{
		private static ReadOnlySpan<byte> PngSignature => [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

		private readonly ClientCertificateAuthenticator _authenticator;
		private readonly ClipboardBlobStore _store;

		public ClipboardFunctions(ClientCertificateAuthenticator authenticator, ClipboardBlobStore store)
		{
			_authenticator = authenticator;
			_store = store;
		}

		[Function(nameof(UploadClipboard))]
		public async Task<IActionResult> UploadClipboard(
			[HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "clipboard")] HttpRequest request,
			CancellationToken cancellationToken)
		{
			var deviceName = await _authenticator.GetDeviceNameAsync(request, cancellationToken);
			if (deviceName is null)
			{
				return new UnauthorizedResult();
			}

			if (!request.HasJsonContentType())
			{
				return new StatusCodeResult(StatusCodes.Status415UnsupportedMediaType);
			}

			UploadClipboardRequest? upload;
			try
			{
				upload = await request.ReadFromJsonAsync<UploadClipboardRequest>(cancellationToken);
				if (upload is { DataType: ClipboardDataType.RichText, Content: { Length: > 0 } richContent }
					&& JsonSerializer.Deserialize<ClipboardRichText>(richContent, JsonSerializerOptions.Web) is not { HasFormatting: true })
				{
					return new BadRequestResult();
				}
			}
			catch (JsonException)
			{
				return new BadRequestResult();
			}

			if (upload?.Content is not { Length: > 0 } content
				|| upload.DataType == ClipboardDataType.Unknown || !Enum.IsDefined(upload.DataType))
			{
				return new BadRequestResult();
			}

			request.HttpContext.Response.Headers.CacheControl = "no-store";
			var items = await _store.UploadAsync(content, upload.DataType, deviceName, cancellationToken);
			return new ObjectResult(items) { StatusCode = StatusCodes.Status201Created };
		}

		[Function(nameof(ListClipboard))]
		public async Task<IActionResult> ListClipboard(
			[HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "clipboard")] HttpRequest request,
			CancellationToken cancellationToken)
		{
			if (await _authenticator.GetDeviceNameAsync(request, cancellationToken) is null)
			{
				return new UnauthorizedResult();
			}

			request.HttpContext.Response.Headers.CacheControl = "no-store";
			var items = await _store.ListAsync(cancellationToken);
			return new OkObjectResult(items);
		}

		[Function(nameof(DownloadClipboard))]
		public async Task<IActionResult> DownloadClipboard(
			[HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "clipboard/{id}")] HttpRequest request,
			string id, CancellationToken cancellationToken)
		{
			if (await _authenticator.GetDeviceNameAsync(request, cancellationToken) is null)
			{
				return new UnauthorizedResult();
			}

			request.HttpContext.Response.Headers.CacheControl = "no-store";
			if (!Guid.TryParseExact(id, "N", out _))
			{
				return new BadRequestResult();
			}

			if (await _store.DownloadAsync(id, cancellationToken) is not { } download)
			{
				return new NotFoundResult();
			}

			var contentType = download.DataType switch
			{
				ClipboardDataType.PlainText => "text/plain; charset=utf-8",
				ClipboardDataType.Image => "image/png",
				ClipboardDataType.RichText => ClipboardRichText.MediaType,
				ClipboardDataType.Unknown => download.Content.AsSpan().StartsWith(PngSignature)
					? "image/png"
					: "text/plain; charset=utf-8",
				_ => "application/octet-stream"
			};
			request.HttpContext.Response.Headers["X-Content-Type-Options"] = "nosniff";
			return new FileContentResult(download.Content, contentType);
		}
	}
}
