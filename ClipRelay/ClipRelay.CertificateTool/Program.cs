using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ClipRelay;
using ClipRelay.CertificateTool;

Console.InputEncoding = Encoding.UTF8;
Console.OutputEncoding = Encoding.UTF8;

try
{
	var defaultName = Environment.MachineName;
	Console.Write($"端末名（未入力なら {defaultName}） > ");
	var input = Console.ReadLine();
	if (input is null)
	{
		Console.Error.WriteLine("端末名の入力が終了したため、作成を取り消しました。");
		return 1;
	}

	var deviceName = string.IsNullOrWhiteSpace(input) ? defaultName : input.Trim();
	if (deviceName.Length > 64 || deviceName.Any(char.IsControl))
	{
		Console.Error.WriteLine("端末名は制御文字を含まない 64 文字以内で入力してください。");
		return 1;
	}

	var (certificate, created) = ClientCertificateStore.GetOrCreate(deviceName);
	Console.WriteLine(created
		? "ClipRelay のクライアント証明書ファイルを作成しました。"
		: "この端末名で作成済みの有効な証明書があります。");
	ShowCertificate(certificate);
	return 0;
}
catch (Exception e) when (e is CryptographicException or UnauthorizedAccessException or IOException or JsonException)
{
	Console.Error.WriteLine($"証明書ファイルまたは証明書一覧の操作に失敗しました。{e.Message}");
	return 1;
}

static void ShowCertificate(ClientCertificateInfo certificate)
{
	Console.WriteLine($"端末名             {certificate.DeviceName}");
	Console.WriteLine($"有効期限           {certificate.ExpiresAt:yyyy-MM-dd HH:mm zzz}");
	Console.WriteLine($"SHA-256 指紋       {certificate.Sha256Fingerprint}");
	Console.WriteLine($"証明書ファイル     {Path.Combine(AppContext.BaseDirectory, certificate.FileName)}");
	Console.WriteLine($"証明書一覧         {ClientCertificateStore.IndexPath}");
	var hasPassword = !string.IsNullOrEmpty(certificate.Password);
	Console.WriteLine(hasPassword
		? "PFX のパスワードは証明書一覧の password に保存されています。"
		: "証明書一覧の password に、作成時の PFX パスワードを追記できます。");
	Console.WriteLine();
	Console.WriteLine("Function App の「環境変数」→「アプリ設定」に以下を追加してください。");
	Console.WriteLine($"名前               ClipRelay__ClientCertificates__{certificate.Sha256Fingerprint}");
	Console.WriteLine($"値                 {certificate.DeviceName}");
	Console.WriteLine();
	Console.WriteLine("Tray の appsettings.json ローカル設定ファイル（フォルダーやファイルがなければ作成）");
	Console.WriteLine("この端末用の PFX ファイルを ClipRelay.Tray.exe と同じフォルダーにコピーしてください。");
	Console.WriteLine($"{CloudSettings.SectionName}:{CloudSettings.BaseUrl} に Function App の HTTPS URL を入力してください。");
	Console.WriteLine("Tray の appsettings.json の該当箇所を以下のように設定（既存の設定には以下の項目を追加）");
	Console.WriteLine($$"""
		{
		  "{{CloudSettings.SectionName}}": {
		    "{{CloudSettings.BaseUrl}}": "",
		    "{{CloudSettings.ClientCertificatePath}}": "{{certificate.FileName}}",
		    "{{CloudSettings.ClientCertificatePassword}}": {{JsonSerializer.Serialize(hasPassword ? certificate.Password : "<作成時のパスワード>")}}
		  }
		}
		""");
	Console.WriteLine("設定を保存したら Tray を再起動してください。");
}
