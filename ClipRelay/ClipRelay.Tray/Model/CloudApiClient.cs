using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace ClipRelay.Tray.Model
{
	internal sealed class CloudApiClient : IDisposable
	{
		private const string ClientAuthenticationOid = "1.3.6.1.5.5.7.3.2";
		private readonly Uri _baseAddress;
		private readonly X509Certificate2? _certificate;
		private readonly HttpClient _client;

		public CloudApiClient(IConfiguration configuration)
		{
			var settings = configuration.GetSection(CloudSettings.SectionName);
			if (!Uri.TryCreate(settings[CloudSettings.BaseUrl]?.Trim(), UriKind.Absolute, out var baseAddress)
				|| baseAddress.Host.Length == 0
				|| baseAddress.UserInfo.Length != 0 || baseAddress.Query.Length != 0 || baseAddress.Fragment.Length != 0)
			{
				throw new InvalidOperationException("Cloud:BaseUrl に Function App の URL を設定してください。");
			}

			var isLocalDebugHttp = false;
#if DEBUG
			isLocalDebugHttp = baseAddress.Scheme == Uri.UriSchemeHttp && baseAddress.IsLoopback;
#endif
			if (!isLocalDebugHttp)
			{
				if (baseAddress.Scheme != Uri.UriSchemeHttps)
				{
					throw new InvalidOperationException("Cloud:BaseUrl に Function App の HTTPS URL を設定してください。");
				}

				_certificate = LoadCertificate(settings);
			}

			_baseAddress = new Uri(baseAddress.AbsoluteUri.TrimEnd('/') + '/');
			var handler = new HttpClientHandler
			{
				ClientCertificateOptions = ClientCertificateOption.Manual,
				AllowAutoRedirect = false,
				UseProxy = !isLocalDebugHttp
			};
			if (_certificate is not null)
			{
				handler.ClientCertificates.Add(_certificate);
			}
			_client = new HttpClient(handler) { BaseAddress = _baseAddress };
#if DEBUG
			if (isLocalDebugHttp)
			{
				_client.DefaultRequestHeaders.Add(CloudSettings.LocalDebugHttpHeader, "true");
			}
#endif
		}

		public Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken = default)
		{
			if (request.RequestUri is null || !Uri.TryCreate(_baseAddress, request.RequestUri, out var destination)
				|| destination.Scheme != _baseAddress.Scheme || destination.Port != _baseAddress.Port
				|| !string.Equals(destination.IdnHost, _baseAddress.IdnHost, StringComparison.OrdinalIgnoreCase)
				|| destination.UserInfo.Length != 0 || request.Headers.Host is not null)
			{
				throw new InvalidOperationException("通信先には Cloud:BaseUrl で設定した接続先を使用してください。");
			}

			request.RequestUri = destination;
			return _client.SendAsync(request, cancellationToken);
		}

		public void Dispose()
		{
			_client.Dispose();
			_certificate?.Dispose();
		}

		private static X509Certificate2 LoadCertificate(IConfigurationSection settings)
		{
			var configuredPath = settings[CloudSettings.ClientCertificatePath]?.Trim();
			if (string.IsNullOrEmpty(configuredPath))
			{
				throw new InvalidOperationException("Cloud:ClientCertificatePath にクライアント証明書の PFX ファイルを指定してください。");
			}

			var password = settings[CloudSettings.ClientCertificatePassword];
			if (string.IsNullOrEmpty(password))
			{
				throw new InvalidOperationException("Cloud:ClientCertificatePassword に PFX のパスワードを設定してください。");
			}

			X509Certificate2 certificate;
			try
			{
				var path = Path.GetFullPath(configuredPath, AppContext.BaseDirectory);
				// Schannel requires a Windows key container. Omit PersistKeySet so it can be cleaned up on disposal.
				certificate = X509CertificateLoader.LoadPkcs12FromFile(path, password, X509KeyStorageFlags.UserKeySet);
			}
			catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or CryptographicException)
			{
				throw new InvalidOperationException("クライアント証明書を読み込めません。PFX ファイルの場所とパスワードを確認してください。", e);
			}

			try
			{
				var now = DateTimeOffset.UtcNow;
				if (!certificate.HasPrivateKey || now < certificate.NotBefore || now >= certificate.NotAfter
					|| certificate.Extensions.OfType<X509KeyUsageExtension>().Any(extension =>
						!extension.KeyUsages.HasFlag(X509KeyUsageFlags.DigitalSignature))
					|| !certificate.Extensions.OfType<X509EnhancedKeyUsageExtension>().Any(extension =>
						extension.EnhancedKeyUsages.Cast<Oid>().Any(oid => oid.Value == ClientAuthenticationOid)))
				{
					throw new InvalidOperationException("秘密鍵付きの有効なクライアント認証用証明書を指定してください。");
				}
				return certificate;
			}
			catch
			{
				certificate.Dispose();
				throw;
			}
		}
	}
}
