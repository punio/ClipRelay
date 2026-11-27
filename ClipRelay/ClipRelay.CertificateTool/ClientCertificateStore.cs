using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;

namespace ClipRelay.CertificateTool
{
	internal static class ClientCertificateStore
	{
		private const string ClientAuthenticationOid = "1.3.6.1.5.5.7.3.2";
		private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true };
		public static string IndexPath { get; } = Path.Combine(AppContext.BaseDirectory, "certificates.json");

		public static (ClientCertificateInfo Certificate, bool Created) GetOrCreate(string deviceName)
		{
			using var fileLock = new FileStream(Path.Combine(AppContext.BaseDirectory, ".certificates.lock"),
				FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, bufferSize: 1, options: FileOptions.DeleteOnClose);
			var certificates = ReadIndex();
			var now = DateTimeOffset.UtcNow;
			var current = certificates
				.Where(certificate => string.Equals(certificate.DeviceName, deviceName, StringComparison.OrdinalIgnoreCase)
					&& certificate.ExpiresAt > now
					&& File.Exists(Path.Combine(AppContext.BaseDirectory, certificate.FileName)))
				.MaxBy(certificate => certificate.ExpiresAt);
			if (current is not null)
			{
				return (current, false);
			}

			var subject = new X500DistinguishedNameBuilder();
			subject.AddCommonName(deviceName);
			subject.AddOrganizationalUnitName("ClipRelay Client");

			using var rsa = RSA.Create(3072);
			var request = new CertificateRequest(subject.Build(), rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
			request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, critical: true));
			request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, critical: true));
			request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection { new(ClientAuthenticationOid) }, critical: false));
			using var createdCertificate = request.CreateSelfSigned(now.AddMinutes(-5), now.AddYears(100));
			var fingerprint = createdCertificate.GetCertHashString(HashAlgorithmName.SHA256);
			var password = Convert.ToBase64String(RandomNumberGenerator.GetBytes(24));
			var info = new ClientCertificateInfo(deviceName, $"cliprelay-{fingerprint}.pfx", fingerprint, createdCertificate.NotAfter, password);
			var certificatePath = Path.Combine(AppContext.BaseDirectory, info.FileName);
			var pfx = createdCertificate.ExportPkcs12(Pkcs12ExportPbeParameters.Pbes2Aes256Sha256, password);
			WriteAtomically(certificatePath, pfx, overwrite: false);
			try
			{
				certificates.Add(info);
				WriteAtomically(IndexPath, JsonSerializer.SerializeToUtf8Bytes(certificates, JsonOptions), overwrite: true);
			}
			catch
			{
				File.Delete(certificatePath);
				throw;
			}
			return (info, true);
		}

		private static List<ClientCertificateInfo> ReadIndex()
		{
			try
			{
				var certificates = JsonSerializer.Deserialize<List<ClientCertificateInfo>>(File.ReadAllBytes(IndexPath), JsonOptions);
				if (certificates is null || certificates.Any(certificate => certificate is null
					|| string.IsNullOrWhiteSpace(certificate.DeviceName)
					|| certificate.Sha256Fingerprint is not { Length: 64 } fingerprint || !fingerprint.All(Uri.IsHexDigit)
					|| certificate.FileName != $"cliprelay-{fingerprint}.pfx"))
				{
					throw new JsonException("証明書一覧に不正な項目があります。");
				}
				return certificates;
			}
			catch (FileNotFoundException)
			{
				return [];
			}
		}

		private static void WriteAtomically(string path, byte[] contents, bool overwrite)
		{
			var temporaryPath = Path.Combine(AppContext.BaseDirectory, $".certificates-{Guid.NewGuid():N}.tmp");
			try
			{
				File.WriteAllBytes(temporaryPath, contents);
				File.Move(temporaryPath, path, overwrite);
			}
			finally
			{
				File.Delete(temporaryPath);
			}
		}
	}

	internal sealed record ClientCertificateInfo(
		string DeviceName, string FileName, string Sha256Fingerprint, DateTimeOffset ExpiresAt, string? Password = null);
}
