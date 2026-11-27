using System;
using System.Collections.Generic;
using System.Text;

namespace ClipRelay.Functions.Model
{
	internal static class Constants
	{
		public const string SectionName = "ClipRelay";

		/// <summary>
		/// 暗号化キーの設定名
		/// 環境変数に ClipRelay__ContentEncryptionKey という名前で設定する
		/// </summary>
		public const string ContentEncryptionKey = "ContentEncryptionKey";

		/// <summary>
		/// クライアントの設定名
		/// 環境変数に ClipRelay__ClientCertificates__{fingerprint} という名前で設定する
		/// </summary>
		public const string ClientCertificates = "ClientCertificates";

		/// <summary>
		/// 保存するクリップボードデータの最大件数
		/// 環境変数に ClipRelay__MaxClipboardItems という名前で設定する
		/// </summary>
		public const string MaxClipboardItems = "MaxClipboardItems";
	}
}
