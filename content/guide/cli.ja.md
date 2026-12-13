# ネイティブ CLI と自動化

`nawa` はデスクトップと同じ文書エンジン、エージェント、プロファイルを使う C#/.NET 実行ファイルです。Nawa の UI と CLI に Node、npm、Rust、ブラウザーランタイムは不要です。任意の外部 MCP サーバーや設定したローカルモデル実行ファイルには別の要件があります。Office ファイルの取り込みにはネイティブ C# パーサーを使用します。

## 起動

ソースでは standalone フォルダーから .NET 10 SDK を使用します。公開パッケージでは Windows の `nawa.exe` または対応 OS の `nawa` を実行します。

```powershell
dotnet run --project src/Nawa.Cli/Nawa.Cli.csproj -- help
dotnet run --project src/Nawa.Desktop/Nawa.Desktop.csproj -- "C:\Work\Report.docx"
```

Windows の公開フォルダーでは `.\cli\nawa.exe help` で同梱 CLI を直接起動できます。`cli` フォルダーを PATH に追加する方法もあります。デスクトップは `Nawa.exe` です。

デスクトップの起動引数に実在ファイルを渡すと開きます。以下は CLI が PATH にある例です。空白を含むパスは引用符で囲みます。`--json` は状態・詳細・エラーを構造化し、診断と承認は標準エラーに出力します。Ctrl+C で停止を要求します。

## 読み取りと作成

```powershell
nawa info "C:\Work\Report.docx" --json
nawa read "C:\Work\Report.docx" --json
nawa extract "C:\Work\Report.pdf" --json
nawa guide sheets --json
nawa check "C:\Work\Report.docx" --json
nawa create --type markdown --out "C:\Work\Summary.md" --content "# 要約"
```

info は形式、版、警告、機能、read はテキスト・構造・安定 ID、extract は元の位置付きの抽出ブロックと利用可能な OCR、guide は実際の操作一覧です。check は構造と同じバイト列であることを検査し、見た目や事実の正しさは保証しません。

create は `--type`、`--out`、任意の `--title`、`--content` または `--from`、操作配列 `--ops` を受け付けます。既存ファイルは上書きしません。種類は docs、sheets、slides、pdf、markdown、html、text で、拡張子を合わせます。

## 操作をまとめて適用する

UTF-8 の `edit.json` に操作配列を保存します。

```json
[{"operation":"append_paragraph","args":{"text":"確認済みの結論"}}]
```

```powershell
nawa docs apply "C:\Work\Report.docx" --ops edit.json --dry-run --json
nawa docs apply "C:\Work\Report.docx" --ops edit.json --out "C:\Work\Report-reviewed.docx" --json
```

`--ops` はファイル、直接の JSON、標準入力の `-` に対応します。全操作がメモリー上で成功してから一度だけ保存します。dry-run はディスクを変更しません。`--out` がなければ原本へ保存します。`--expected-file-revision` でレビューした SHA-256 を指定できます。既存の別名ファイルを上書きするには `--overwrite` が必要です。形式別の別名は docs、sheet、slides、pdf です。

## 書き出し

```powershell
nawa docs export "C:\Work\Report.docx" --out "C:\Work\Report.pdf" --json
nawa slides export "C:\Work\Deck.pptx" --out "C:\Work\Deck.pdf"
nawa sheet export "C:\Work\Sales.xlsx" --out "C:\Work\Sales.csv" --sheet "Sheet1"
```

拡張子から PDF/TXT/CSV/TSV を選び、`--format` で明示もできます。Word、シート、スライド、PDF、画像はネイティブ PDF に対応します。CSV/TSV には read で確認した一つのシート ID または名前が必要です。数式を出す目的のときだけ `--formulas` を付けます。原本と同じパスや既存の出力は拒否します。警告と見た目を確認してください。

## プロファイル、エージェント、分析

`nawa chat "依頼内容"` は実際のエージェントを実行し、完了を待ちます。`--model`、`--conversation`、`--workspace`、`--skills id,id`、`--reasoning`、`--profile` を指定できます。チャットモデルの設定が必要です。ツール操作は端末で個別に承認し、入力をリダイレクトした場合は承認しません。

`--profile` を省略すると `NAWA_DATA_DIR`、未設定ならデスクトップと同じローカルアプリデータの `NawaStandalone`（Windows は `%LOCALAPPDATA%\NawaStandalone`）を使います。ファイルだけのコマンドはプロファイルをロックしません。プロファイルは排他ロックするため、同じプロファイルのデスクトップを閉じます。Linux/macOS の暗号化プロファイルは `NAWA_VAULT_PASSWORD` または対話端末の非表示入力が必要です。パスワードをコマンド引数に入れないでください。Windows Release のプロファイル操作には PC 承認が適用されます。

プロファイル操作で残った未保存の文書は、通常終了時にデスクトップから復元できるようチェックポイントを作ります。原本は保存・上書きしないため、完成ファイルが必要なら明示的な保存を依頼してください。

`nawa analytics` は catalog、dataset、query、statistics、sql、previewImport、import、export、remove に対応します。`--args request.json` で要求を渡します。まずプレビューし、ハッシュ、サンプル、列 ID と型、ロケール、行の意味を確認します。別の端末呼び出しでの import は次の形です。

```json
{
  "source":{"path":"C:\\Work\\sales.csv","headerRow":1},
  "review":{
    "sourceHash":"確認したソースハッシュをコピー",
    "reviewed":true,
    "grain":"1 行につき 1 件の売上",
    "columns":[{"id":"c1","name":"売上 ID","type":"text"}],
    "invalidValues":"reject"
  }
}
```

import はソースがそのハッシュのままであることを再確認して、明示した定義を登録します。プレビュー ID は一つのプロセス内だけの一時 ID なので、別の CLI 呼び出しへ持ち越しません。MCP では同じ起動中のセッションで preview/commit を行えます。[データ分析](knowledge-analytics) を参照してください。

`nawa api method --args request.json` は信頼されたローカルユーザー向け API です。MCP の無制限ツールとしては公開しません。承認と完了待ちには `api chat.send` ではなく chat を使います。CLI から既に起動中のデスクトップの未保存タブは制御しません。

## MCP サーバー

```powershell
nawa mcp --root "C:\Work"
nawa mcp --root "C:\Work" --allow-write
```

stdio の文書ツールと操作ガイドを提供します。既定は読み取り専用で、`--allow-write` は固定したルート内への起動時許可です。`--profile` は範囲を確認した分析ツールを追加します。ツール引数でルートや権限を拡大できません。[MCP](mcp) に設定と上限を説明しています。

## 差し込み印刷の自動化

実際の **MERGEFIELD** フィールドを含む Word テンプレートを使用します。CSV、TSV、XLSX から宛先データを読み込み、列名と値を確認してから 1 件をプレビューします。プレビューは DOCX の base64 と元ファイルのハッシュを返し、保存先もテンプレートも変更しません。

```powershell
nawa mailmerge import "C:\Work\people.xlsx" --sheet "Recipients" --json
nawa mailmerge preview "C:\Work\Letter.docx" --record recipient.json --json
nawa mailmerge export "C:\Work\Letter.docx" --records recipients.json --out "C:\Work\Letters.docx" --expected-file-revision REVIEWED_SHA256 --json
nawa mailmerge export "C:\Work\Letter.docx" --records recipients.json --out "C:\Work\Letters.zip" --mode archive --expected-file-revision REVIEWED_SHA256 --json
```

`recipient.json` は `{"Name":"Amina"}` のような 1 件のオブジェクト、`recipients.json` はその配列です。`--expected-file-revision` にはプレビューまたは read が返した元ファイルのハッシュを指定します。確認後にテンプレートが変わると出力は停止します。combined モードは 1 つの DOCX、archive モードは宛先ごとの DOCX を含む ZIP を作成します。上限は 1,000 件で、保存先は新しい名前が必要です。メール送信やテンプレートの上書きは行いません。読み込み時の `--delimiter` には区切り文字を 1 文字指定できます。

MCP サーバーにも固定ツール `mailmerge_import`、`mailmerge_preview`、`mailmerge_export` があります。読み込みとプレビューは読み取り専用です。出力にはプロセス起動時の `--allow-write`、許可されたルート内の保存先、確認済みハッシュが必要です。チャットのエージェントは出力ごとに承認を求め、作成ファイルを明示的に検証できる結果として登録します。

## 数式の参照関係を追跡する

`read` でワークシート ID を取得し、セルの直接の参照元、またはそのセルを参照する数式を確認します。

```powershell
nawa sheet trace "C:\Work\Sales.xlsx" --sheet "1" --cell "D6" --direction precedents --json
nawa sheet trace "C:\Work\Sales.xlsx" --sheet "1" --cell "B2" --direction dependents --json
```

この操作は読み取り専用です。参照セル・範囲、ソースのリビジョン、動的参照や未対応の参照に関する警告を返します。解決できない参照がある場合に、依存関係が完全であるとは表示しません。ネイティブ MCP の `sheet_trace` は許可されたルート内で動作し、`expectedFileRevision` を指定すると確認済みの内容に結果を結び付けられます。エージェントの `trace_spreadsheet_formula` にも文書リビジョンが必要です。デスクトップでは数式コントロールの横から同じ操作を実行できます。
