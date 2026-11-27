using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using ClipRelay.Functions.Model;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;

namespace ClipRelay.Functions.Functions
{
	public sealed class ClientCertificateAuthenticator
	{
		private const string ClientAuthenticationOid = "1.3.6.1.5.5.7.3.2";
		private const string AppServiceCertificateHeader = "X-ARR-ClientCert";
		private readonly IConfigurationSection _settings;

		public ClientCertificateAuthenticator(IConfiguration configuration)
		{
			_settings = configuration.GetSection("ClipRelay");
		}

		public async Task<string?> GetDeviceNameAsync(HttpRequest request, CancellationToken cancellationToken)
		{
#if DEBUG
			if (IsLocalDebugHttpRequest(request))
			{
				return Environment.MachineName;
			}
#endif

			var clientCertificate = await request.HttpContext.Connection.GetClientCertificateAsync(cancellationToken);
			if (clientCertificate is not null)
			{
				return GetAllowedDeviceName(clientCertificate);
			}

			// Enable forwarded certificates behind App Service with required client certificates.
			if (!_settings.GetValue<bool>("TrustAppServiceClientCertificateHeader")
				|| !request.Headers.TryGetValue(AppServiceCertificateHeader, out var header)
				|| header.Count != 1 || string.IsNullOrWhiteSpace(header[0]))
			{
				return null;
			}

			try
			{
				using var certificate = X509CertificateLoader.LoadCertificate(Convert.FromBase64String(header[0]!));
				return GetAllowedDeviceName(certificate);
			}
			catch (Exception e) when (e is FormatException or CryptographicException)
			{
				return null;
			}
		}

#if DEBUG
		private bool IsLocalDebugHttpRequest(HttpRequest request)
		{
			if (!_settings.GetValue<bool>("AllowLocalDebugHttp") || request.IsHttps
				|| request.HttpContext.Connection.RemoteIpAddress is not { } remoteAddress
				|| !IPAddress.IsLoopback(remoteAddress)
				|| !request.Headers.TryGetValue(CloudSettings.LocalDebugHttpHeader, out var debugHeader)
				|| debugHeader.Count != 1 || debugHeader[0] != "true")
			{
				return false;
			}

			var host = request.Host.Host;
			return string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase)
				|| (IPAddress.TryParse(host, out var address) && IPAddress.IsLoopback(address));
		}
#endif

		private string? GetAllowedDeviceName(X509Certificate2 certificate)
		{
			var now = DateTimeOffset.UtcNow;
			if (now < certificate.NotBefore || now > certificate.NotAfter
				|| !certificate.Extensions.OfType<X509EnhancedKeyUsageExtension>().Any(extension =>
					extension.EnhancedKeyUsages.Cast<Oid>().Any(oid => oid.Value == ClientAuthenticationOid)))
			{
				return null;
			}

			var fingerprint = certificate.GetCertHashString(HashAlgorithmName.SHA256);
			var deviceName = _settings.GetSection(Constants.ClientCertificates)[fingerprint]?.Trim();
			return string.IsNullOrWhiteSpace(deviceName) ? null : deviceName;
		}
	}
}
