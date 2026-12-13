# 独立版のインストールと起動

このエディションは独立したディレクトリから C#／.NET と Avalonia でビルドします。旧 Nawa、Electron、Node.js、npm、Rust、旧エディターワーカーは不要です。描画、フォント、データベース、PDF のネイティブライブラリは .NET の依存関係として配布します。

## ソースから起動する

.NET 10 SDK を用意し、`global.json` と `src` がある独立版のディレクトリで実行します。

```powershell
dotnet restore .\Nawa.slnx --locked-mode --disable-parallel -m:1
dotnet build .\Nawa.slnx --no-restore -m:1 /p:UseSharedCompilation=false
dotnet run --project .\src\Nawa.Desktop\Nawa.Desktop.csproj --no-build
```

SDK の範囲は `global.json` に従います。NuGet が管理ライブラリとネイティブライブラリを復元します。旧リポジトリの JavaScript ビルド手順は使いません。

## 発行済みアプリ

自己完結型の発行には対象 OS 用の .NET ランタイムが含まれます。Windows x64 の例です。

```powershell
.\Build.ps1 -Configuration Release -Test -Smoke -Publish -Runtime win-x64
```

ヘルパーは完全なポータブル配布を `publish\win-x64` に作成します。デスクトップは `Nawa.exe`、CLI は `.\cli\nawa.exe help` で起動し、フォルダー全体を保管します。自己完結型には別途 .NET ランタイムの導入は不要ですが、フレームワーク依存ビルドには必要です。このコマンドは署名済みインストーラーや Microsoft Store パッケージを作成しません。別 OS 向けビルドの成功だけでは、そこでの表示、ダイアログ、インストール状態を検証したことにはなりません。

## Linux と macOS

`bash build.sh --test --smoke` でビルドと確認を行い、`dotnet run --project src/Nawa.Desktop --no-build` で起動します。Linux x64 の自己完結型配布は `bash build.sh --publish linux-x64` で作成します。ヘルパーは `win-arm64`、`linux-arm64`、`osx-x64`、`osx-arm64` にも対応します。

Linux ではグラフィカルなデスクトップ、fontconfig、FreeType が必要です。WSL のウィンドウ表示には WSLg などの表示環境が必要です。ソースは旧アプリから独立しています。異なる版向けの差分パッチを適用せず、完全な独立版ソースを新しいフォルダーへ展開してください。

## 承認と認証情報

Windows の配布用 Release には署名付き PC 承認があります。承認ウィンドウで要求を作り、認可された承認ファイルを取り込みます。ソース Debug は開発用ポリシーです。承認元の変更や配布版の承認回避を許可するものではありません。

Windows は OS の機能で認証情報を保護します。保管庫のパスフレーズが必要な環境では、表示された手順で作成またはロック解除します。別のパスフレーズを入力しても既存の暗号化情報は復元できません。

### 旧ランタイムを使わない管理者の承認

承認管理ツールもネイティブ C# です。完全な Windows 配布では、既存の署名鍵を所有する Windows アカウントで `admin` の実行ファイルを使います。

```powershell
.\admin\nawa-approval.exe help
.\admin\nawa-approval.exe issue --request "C:\Approvals\PC-01.nawa-request" --licensee "Owner / PC-01" --out "C:\Approvals\PC-01.nawa-license"
```

`list` は発行記録を表示します。`backup --out` はパスワードで暗号化した PEM を作成し、`restore --from` は Nawa が現在信頼する認証元と一致する暗号化バックアップだけを復元します。鍵は従来どおり `%LOCALAPPDATA%\Nawa-License-Authority` にあり、現在の Windows ユーザーの DPAPI で保護されます。署名鍵は配布せず、既存の鍵と出力ファイルは上書きしません。認証元を新規作成するコマンドはありません。ソフトウェア鍵の要求を確認した場合のみ `--allow-software` を指定します。任意の `--expires yyyy-MM-dd` はその日の UTC 23:59:59.999 まで有効です。ソースからの起動、非表示パスワードでのバックアップと復元、別の管理者フォルダーは独立版ソースの `docs/APPROVAL-ADMIN.md` に記載しています。

## データと移行

既定のプロファイルは OS のローカルアプリデータ内の `NawaStandalone` です。開発で分離したい場合は起動前に `NAWA_DATA_DIR` を別の絶対パスに設定します。版を移る前にプロファイルと文書をバックアップしてください。

対応する旧プロファイルは旧アプリを閉じ、**設定 → Nawa について**で取り込みをプレビューします。記録を確認して実行します。認証情報の再設定とナレッジの再索引化が必要です。[設定](settings-integrations)を参照してください。

起動に失敗したらエラーと対象 OS・ランタイムを確認します。起動できた後の診断情報は問題報告に役立ちます。ローカル Web サーバーの URL を開く必要はありません。[問題の解決](troubleshooting)も参照します。

## オプション機能の前提条件

HTML プレビューには OS の Web コンポーネントを使います（Windows は WebView2、Linux は WebKitGTK、macOS は WKWebView）。HTML のプレビューを開くときに読み込みます。メイン UI、Office エディター、ネイティブ Markdown・図・数式・ガイドには不要です。

DOC/DOT（Word 97–2003）、RTF、PPT/PPS/POT、HWP5/HWPX、OpenDocument の ODT/ODP/ODS、バイナリ表計算の XLS/XLSB は C# のネイティブアダプターで読み込みます。LibreOffice は不要です。元のファイルを保持し、対応する新形式へ名前を付けて保存します。未対応の要素は表示されるため、変換後のレイアウトを確認してください。

OCR は Windows 10 バージョン 2004 以降の Windows システム API を使います。パッケージ ID を持つ署名済み MSIX のインストール、既存の PC 承認、Windows にインストールされた OCR 言語が必要です。ポータブル版と Windows 以外では OCR を利用できないことを表示します。Tesseract、traineddata のダウンロード、別の OCR ランタイムは不要です。言語選択には、その PC で実際に使用できる言語が表示されます。[PDF と画像](pdf)も確認してください。Linux／macOS の印刷には CUPS のプリンター設定が必要です。

公開フォルダーの `cli` に C# の CLI も含まれます。デスクトップが既定プロファイルを使用中の場合は別のプロファイルを指定してください。[CLI](cli) を参照し、Content、ライセンス、ネイティブライブラリ、言語データを含むフォルダー全体を保持してください。
