# ClipRelay

ClipRelay は、複数の Windows PC 間でクリップボードの内容をやり取りするアプリです。たとえば、デスクトップ PC でコピーした文章やスクリーンショットを、ノート PC で受け取って貼り付けられます。

送信する PC でボタンを押すと、クリップボードの内容が Azure または OneDrive に保存されます。受け取る PC では、一覧から欲しい項目を選んで取得し、プレビューを見てからクリップボードにコピーできます。対応形式はプレーンテキスト、画像、書式付きテキスト（HTML・RTF）です。

- [ClipRelay.Tray](#cliprelaytrayazure-functions) は Azure Functions と Blob Storage を使います。
- [ClipRelay.Drive](#cliprelaydriveonedrive) は OneDrive を使います。送信は OneDrive の同期、受信は rclone が担当します。

## 用意するもの

- **使う PC** … Windows と .NET 11 デスクトップ ランタイム。以下の手順でビルドした通常の配布物を各 PC で動かすために使います。[.NET 11 のダウンロード](https://dotnet.microsoft.com/download/dotnet/11.0)
- **セットアップに使う PC** … Windows と .NET 11 SDK。
## ClipRelay.Tray（Azure Functions）

- **セットアップに使う PC** … .NET 11 に対応し、Azure Functions を発行できる Visual Studio 環境。
- **Azure** … Azure サブスクリプション、Function App、Azure Storage アカウント。Function App には .NET 11 分離ワーカーとクライアント証明書に対応するホスティング構成が必要です。Azure の利用料金が発生する場合があります。[Azure Functions の .NET 対応状況](https://learn.microsoft.com/ja-jp/azure/azure-functions/dotnet-isolated-process-guide) · [クライアント証明書の構成](https://learn.microsoft.com/ja-jp/azure/app-service/app-service-web-configure-tls-mutual-auth)

### セットアップ

#### 1. Azure に保存先と API を用意する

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

##### 暗号化キーの生成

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

#### 2. Tray と証明書作成ツールをビルドする

リポジトリのルートで PowerShell を開き、次を実行します。

```powershell
dotnet publish .\ClipRelay\ClipRelay.Tray\ClipRelay.Tray.csproj -c Release -o .\Root\Tray
dotnet publish .\ClipRelay\ClipRelay.CertificateTool\ClipRelay.CertificateTool.csproj -c Release -o .\Root\Certificates
```

#### 3. PC ごとに証明書を登録する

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

### 使い方

1. **開く** — `ClipRelay.Tray.exe` を実行し、タスクトレイの ClipRelay アイコンをダブルクリックします。右クリックメニューの **表示** からも開けます。
2. **送る** — 送りたい文章や画像をコピーし、ClipRelay の **クリップボードを送信** を押します。送信に成功すると一覧が更新されます。
3. **受け取る** — 別の PC で **一覧を更新** を押します。一覧には送信時刻（UTC）、送信元の端末名、データの種類が新しい順に表示されます。目的の項目を開き、**取得** を押します。
4. **貼り付ける** — 項目のプレビューを確認して **コピー** を押し、貼り付け先で `Ctrl + V` を押します。書式付きテキストでは **書式付きでコピー** と、テキストを取り出せる場合は **プレーンテキストでコピー** を選べます。

取得済みのデータは EXE と同じ場所の `temp` フォルダーに保存され、再起動後も使えます。クラウドの一覧から消えた項目は、次に一覧を読み込む際にローカルからも削除されます。

ウィンドウを閉じても Release 版はタスクトレイに残ります。アプリを終了するときはトレイアイコンを右クリックして **終了** を選びます。Windows へのログイン時に起動したい場合は、`Win + R` で `shell:startup` を開き、EXE へのショートカットを置きます。[Windows のスタートアップ設定](https://support.microsoft.com/ja-jp/windows/experience/startup-boot/configure-startup-applications-in-windows)

### データの保存とアクセス

登録した端末は、同じ Function App に保存された項目を取得できます。端末のアクセスを取り消すには、Azure のアプリ設定からその端末の `ClipRelay__ClientCertificates__<SHA-256 指紋>` を削除します。

クリップボードの内容は Functions で暗号化してから Blob Storage に保存します。一覧に使う端末名・送信時刻・種類などの情報は JSON として保存され、PC に取得したデータはローカルに平文で保存されます。

## ClipRelay.Drive（OneDrive）

ClipRealy.Tray は Azure 上に Functions を作らないといけないので、Functions なしでも同じような機能を実現する物を作りました

データの共有には OneDrive を使用し、最新の情報を取得するために rclone を使います

このアプリ単体で動作しますが、Functions 形式に比べると待ち時間が長いのでそこが微妙

### 1. OneDrive に共有フォルダーを用意する

OneDrive に専用フォルダーを作ります。以下は OneDrive 直下に `ClipRelay` を作る例です。送信する PC では Windows の OneDrive アプリでそのフォルダーを同期し、エクスプローラーで開けることを確認します。

### 2. rclone をインストールする

Drive で一覧更新や取得を行う各 PC に rclone を用意します。PowerShell で次のコマンドを実行します。[rclone の Windows インストール手順](https://rclone.org/install/#windows)

```powershell
winget install Rclone.Rclone
```

インストール後に PowerShell を開き直し、`rclone version` で起動できることを確認します。ZIP で導入する場合は、公式サイトから Windows 版をダウンロードして展開し、`rclone.exe` があるフォルダーを Windows の PATH に追加します。[rclone のダウンロード](https://rclone.org/downloads/)

### 3. rclone に OneDrive を登録する

1. PowerShell で `rclone config` を実行し、`n` で新しいリモートを作成します。
2. 名前に `onedrive` を入力し、ストレージの種類に `onedrive`（Microsoft OneDrive）を選びます。
3. `client_id` と `client_secret` は空欄のまま Enter を押します。通常は既定の設定で進め、ブラウザー認証を選びます。
4. ブラウザーが開いたら、手順 1 のフォルダーを使える Microsoft アカウントでサインインします。rclone の画面に戻り、OneDrive アカウントと対象ドライブを選んで設定を保存します。[rclone の OneDrive 設定手順](https://rclone.org/onedrive/#configuration)

次のコマンドで対象フォルダーを開けることを確認します。フォルダーにまだファイルがなければ、一覧は空のまま正常終了します。

```powershell
rclone lsf "onedrive:ClipRelay" --max-depth 1
```

`ClipRelay.Drive.exe` の `appsettings.json` の `Drive` を編集します。

| 設定 | 値 |
| --- | --- |
| `SharedFolderPath` | 送信先のローカル同期フォルダー。例 `C:/Users/your-name/OneDrive/ClipRelay`。Windows のパスはこのように `/` で書けます。 |
| `RcloneRemotePath` | 一覧・取得で読む rclone のリモートパス。例 `onedrive:ClipRelay`。`SharedFolderPath` と同じ OneDrive フォルダーを指すように設定します。 |
| `RcloneExecutablePath` | `rclone.exe` のパス。空欄なら Windows の PATH から探します。 |
| `DeviceName` | 一覧とインデックスのファイル名に使う端末名。空欄なら PC のホスト名を使います。PC ごとに異なる名前を指定してください。 |
| `ContentEncryptionKey` | ランダムな 32 バイトを Base64 にした値。[暗号化キーの生成](#暗号化キーの生成)にあるコマンドで一度生成し、同じ値を全端末に設定します。 |
| `MaxClipboardItems` | 端末ごとの最大保持件数。初期値は `10`。`null` を設定すると上限なしです。 |

暗号化キーを記入した `appsettings.json` と rclone の認証情報が入った `rclone.conf` は手元で管理してください。

### 使い方

1. `ClipRelay.Drive.exe` を起動し、タスクトレイのアイコンをダブルクリックします。
2. 送信側で内容をコピーし、**クリップボードを送信** を押します。暗号化された本体と端末別インデックスは、Windows の OneDrive アプリによってクラウドに同期されます。
3. 受信側で **一覧を更新** を押します。rclone は OneDrive に反映されたインデックス（`*.json`）をダウンロードします。
4. 欲しい項目を開き、**取得** を押します。rclone がその本体をダウンロードします。プレビューを確認したら **コピー** を押し、貼り付け先で `Ctrl + V` を押します。

ダウンロード中の一時ファイルは EXE 直下の `rclone` フォルダーに置かれ、読み込み後に削除されます。取得した本体は復号して `temp` に保存されます。送信直後に一覧に出ない場合は、送信側で OneDrive の同期が完了してから **一覧を更新** を押してください。
