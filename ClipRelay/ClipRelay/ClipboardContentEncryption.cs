using System.Security.Cryptography;
using System.Text;

namespace ClipRelay
{
	public static class ClipboardContentEncryption
	{
		private const int EncryptionKeySize = 32;
		private const int EncryptionNonceSize = 12;
		private const int EncryptionTagSize = 16;

		public static byte[] Encrypt(ReadOnlySpan<byte> content, string itemId, string? configuredKey, string settingKey)
		{
			using var aes = CreateCipher(configuredKey, settingKey);
			// aes-gcm-v1 stores nonce, tag, and ciphertext. The item ID is authenticated as ASCII.
			var encrypted = new byte[checked(EncryptionNonceSize + EncryptionTagSize + content.Length)];
			var nonce = encrypted.AsSpan(0, EncryptionNonceSize);
			var tag = encrypted.AsSpan(EncryptionNonceSize, EncryptionTagSize);
			var ciphertext = encrypted.AsSpan(EncryptionNonceSize + EncryptionTagSize);
			RandomNumberGenerator.Fill(nonce);
			aes.Encrypt(nonce, content, ciphertext, tag, Encoding.ASCII.GetBytes(itemId));
			return encrypted;
		}

		public static byte[] Decrypt(ReadOnlySpan<byte> encrypted, string itemId, string? configuredKey, string settingKey)
		{
			if (encrypted.Length <= EncryptionNonceSize + EncryptionTagSize)
			{
				throw new InvalidDataException("The encrypted clipboard blob is incomplete.");
			}

			var nonce = encrypted[..EncryptionNonceSize];
			var tag = encrypted.Slice(EncryptionNonceSize, EncryptionTagSize);
			var ciphertext = encrypted[(EncryptionNonceSize + EncryptionTagSize)..];
			using var aes = CreateCipher(configuredKey, settingKey);
			var content = new byte[ciphertext.Length];
			aes.Decrypt(nonce, ciphertext, tag, content, Encoding.ASCII.GetBytes(itemId));
			return content;
		}

		private static AesGcm CreateCipher(string? configuredKey, string settingKey)
		{
			Span<byte> key = stackalloc byte[EncryptionKeySize];
			try
			{
				if (configuredKey is null || !Convert.TryFromBase64String(configuredKey, key, out var keySize) || keySize != key.Length)
				{
					throw new InvalidOperationException($"{settingKey} に Base64 でエンコードした 32 バイトの暗号化キーを設定してください。");
				}

				return new AesGcm(key, EncryptionTagSize);
			}
			finally
			{
				CryptographicOperations.ZeroMemory(key);
			}
		}
	}
}
