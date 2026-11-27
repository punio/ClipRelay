# ClipRelay

ClipRelay は、複数の Windows PC 間でクリップボードの内容をやり取りするアプリです。たとえば、デスクトップ PC でコピーした文章やスクリーンショットを、ノート PC で受け取って貼り付けられます。

送信する PC でボタンを押すと、クリップボードの内容が自分の Azure 環境に保存されます。受け取る PC では、一覧から欲しい項目を選んで取得し、プレビューを見てからクリップボードにコピーできます。対応形式はプレーンテキスト、画像、書式付きテキスト（HTML・RTF）です。

## 用意するもの

- **使う PC** … Windows と .NET 11 デスクトップ ランタイム。以下の手順でビルドした通常の配布物を各 PC で動かすために使います。[.NET 11 のダウンロード](https://dotnet.microsoft.com/download/dotnet/11.0)
- **セットアップに使う PC** … Windows と .NET 11 SDK。Visual Studio を使う場合は、.NET 11 に対応し、Azure Functions を発行できる環境を用意してください。
- **Azure** … Azure サブスクリプション、Function App、Azure Storage アカウント。Function App には .NET 11 分離ワーカーとクライアント証明書に対応するホスティング構成が必要です。Azure の利用料金が発生する場合があります。[Azure Functions の .NET 対応状況](https://learn.microsoft.com/ja-jp/azure/azure-functions/dotnet-isolated-process-guide) · [クライアント証明書の構成](https://learn.microsoft.com/ja-jp/azure/app-service/app-service-web-configure-tls-mutual-auth)

## セットアップ

### 1. Azure に保存先と API を用意する

1. Azure Portal で Function App を作成します。以下は Windows、Functions 4.x、.NET 11 分離ワーカーでの構成例です。
2. Function App の `AzureWebJobsStorage` が参照するストレージアカウントに、匿名アクセスを無効にした Blob コンテナー `cliprelay` を作成します。
3. Function App の **構成 → 全般設定** で **HTTPS のみ** を有効にし、**クライアント証明書モード**を **必須（Required）** にします。
4. **設定 → 環境変数 → アプリ設定**に、次の値を設定します。

| 名前 | 値 |
| --- | --- |
| `AzureWebJobsStorage` | 上で使ったストレージアカウントの接続文字列。作成時に設定済みなら、その値を使います。 |
| `ClipRelay__TrustAppServiceClientCertificateHeader` | `true`。Azure が受け取ったクライアント証明書を Functions 側で検証するために使います。 |
| `ClipRelay__ContentEncryptionKey` | ランダムな 32 バイトを Base64 にした値。下のコマンドで生成できます。 |
| `ClipRelay__MaxClipboardItems` | 保存件数の上限（任意）。例は `100`。超過分は古い順に削除されます。省略するとアプリによる件数制限はありません。 |

暗号化キーはセットアップ時に一度生成し、控えを安全な場所に保管します。保存済みデータの読み出しにも同じキーが必要です。

```powershell
$key = [byte[]]::new(32)
$rng = [System.Security.Cryptography.RandomNumberGenerator]::Create()
try {
    $rng.GetBytes($key)
    [Convert]::ToBase64String($key)
} finally {
    $rng.Dispose()
}
```

設定が済んだら Visual Studio で [ClipRelay.slnx](ClipRelay/ClipRelay.slnx) を開き、`ClipRelay.Functions` プロジェクトを Release 構成で作成した Function App に発行します。[Azure Functions の発行手順](https://learn.microsoft.com/ja-jp/azure/azure-functions/functions-develop-vs#publish-to-azure)

### 2. Tray と証明書作成ツールをビルドする

リポジトリのルートで PowerShell を開き、次を実行します。

```powershell
dotnet publish .\ClipRelay\ClipRelay.Tray\ClipRelay.Tray.csproj -c Release -o .\Root\Tray
dotnet publish .\ClipRelay\ClipRelay.CertificateTool\ClipRelay.CertificateTool.csproj -c Release -o .\Root\Certificates
```

### 3. PC ごとに証明書を登録する

1. `Root\Certificates\ClipRelay.CertificateTool.exe` を起動し、一覧に表示したい端末名を入力します。空欄で Enter を押すと、Windows のコンピューター名を使います。使う PC ごとに別の端末名で作成してください。
2. ツールが表示する `ClipRelay__ClientCertificates__<SHA-256 指紋>` を、Function App の **環境変数 → アプリ設定**に追加します。値は入力した端末名です。
3. 各 PC に `Root\Tray` の配布物一式をコピーし、その PC 用の `.pfx` ファイルを `ClipRelay.Tray.exe` と同じフォルダーに置きます。証明書ストアへの登録は不要です。
4. EXE と同じフォルダーにある `appsettings.json` の `Cloud` を編集します。HTTPS の URL には Function App のホスト名までを指定します。PFX のファイル名とパスワードはツールの出力、またはツールと同じフォルダーの `certificates.json` で確認できます。

```json
{
  "Cloud": {
    "BaseUrl": "https://your-function-app.azurewebsites.net/",
    "ClientCertificatePath": "cliprelay-証明書の指紋.pfx",
    "ClientCertificatePassword": "作成したPFXのパスワード"
  }
}
```

`certificates.json` には各 PFX のパスワードが含まれます。PFX、パスワードを設定した `appsettings.json`、`certificates.json`、Azure の接続文字列や暗号化キーは手元で管理し、GitHub には公開しないでください。

## 使い方

1. **開く** — `ClipRelay.Tray.exe` を実行し、タスクトレイの ClipRelay アイコンをダブルクリックします。右クリックメニューの **表示** からも開けます。
2. **送る** — 送りたい文章や画像をコピーし、ClipRelay の **クリップボードを送信** を押します。送信に成功すると一覧が更新されます。
3. **受け取る** — 別の PC で **一覧を更新** を押します。一覧には送信時刻（UTC）、送信元の端末名、データの種類が新しい順に表示されます。目的の項目を開き、**取得** を押します。
4. **貼り付ける** — 項目のプレビューを確認して **コピー** を押し、貼り付け先で `Ctrl + V` を押します。書式付きテキストでは **書式付きでコピー** と、テキストを取り出せる場合は **プレーンテキストでコピー** を選べます。

取得済みのデータは EXE と同じ場所の `temp` フォルダーに保存され、再起動後も使えます。クラウドの一覧から消えた項目は、次に一覧を読み込む際にローカルからも削除されます。

ウィンドウを閉じても Release 版はタスクトレイに残ります。アプリを終了するときはトレイアイコンを右クリックして **終了** を選びます。Windows へのログイン時に起動したい場合は、`Win + R` で `shell:startup` を開き、EXE へのショートカットを置きます。[Windows のスタートアップ設定](https://support.microsoft.com/ja-jp/windows/experience/startup-boot/configure-startup-applications-in-windows)

## データの保存とアクセス

登録した端末は、同じ Function App に保存された項目を取得できます。端末のアクセスを取り消すには、Azure のアプリ設定からその端末の `ClipRelay__ClientCertificates__<SHA-256 指紋>` を削除します。

クリップボードの内容は Functions で暗号化してから Blob Storage に保存します。一覧に使う端末名・送信時刻・種類などの情報は JSON として保存され、PC に取得したデータはローカルに平文で保存されます。
