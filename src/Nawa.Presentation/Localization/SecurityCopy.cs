namespace Nawa.Presentation.Localization;

internal static class SecurityCopy
{
    public static readonly IReadOnlyDictionary<string, string[]> Entries = new Dictionary<string, string[]>
    {
        ["mxcTitle"] = ["Agent protection · Microsoft MXC", "エージェント保護 · Microsoft MXC", "حماية الوكيل · Microsoft MXC"],
        ["mxcEnable"] = ["Enable MXC protection", "MXC 保護を有効にする", "تمكين حماية MXC"],
        ["mxcHint"] = ["When enabled, commands and local MCP processes require an available MXC backend. File and network tools follow the captured policy. Changes apply to new tasks; an unavailable sandbox blocks the operation.", "有効にするとコマンドとローカル MCP は MXC 内で実行されます。ファイル・通信ツールは保存したポリシーに従います。変更は新しいタスクに適用され、利用できない場合は実行を拒否します。", "عند التمكين، تتطلب الأوامر وعمليات MCP المحلية بيئة MXC متاحة. تتبع أدوات الملفات والشبكة السياسة المحفوظة. تسري التغييرات على المهام الجديدة، ويُمنع التنفيذ عند تعذر العزل."],
        ["mxcNetwork"] = ["Agent network access", "エージェントのネットワーク接続", "وصول الوكيل إلى الشبكة"],
        ["mxcNetworkBlocked"] = ["Blocked", "ブロック", "محظور"],
        ["mxcNetworkAllowed"] = ["Allowed, including local networks", "許可（ローカルネットワークを含む）", "مسموح، بما في ذلك الشبكات المحلية"],
        ["mxcModelConnectionHint"] = ["Your configured model connection remains available. Network permission applies to agent tools and contained workloads.", "設定済みのモデル接続は維持されます。通信権限はエージェントツールと隔離された処理に適用されます。", "يبقى اتصال النموذج الذي أعددته متاحًا. ينطبق إذن الشبكة على أدوات الوكيل والعمليات المعزولة."],
        ["mxcReadFolders"] = ["Additional read-only folders", "追加の読み取り専用フォルダー", "مجلدات إضافية للقراءة فقط"],
        ["mxcWriteFolders"] = ["Writable folders", "書き込みを許可するフォルダー", "المجلدات المسموح بالكتابة فيها"],
        ["mxcDeniedFolders"] = ["Denied folders", "アクセスを拒否するフォルダー", "المجلدات المحظورة"],
        ["mxcPathsHint"] = ["One absolute path per line. Selected workspaces/files are readable. Writes also require an explicit writable folder and tool approval. Denied paths take priority.", "1 行に絶対パスを 1 つ指定します。選択済みのワークスペース・ファイルは読み取れます。書き込みにはフォルダーの許可とツール承認が必要です。拒否パスが優先されます。", "مسار مطلق واحد في كل سطر. يمكن قراءة مساحات العمل والملفات المحددة. تتطلب الكتابة مجلدًا مصرحًا به وموافقة الأداة. تكون الأولوية للمسارات المحظورة."],
        ["mxcTimeout"] = ["Command time limit (seconds)", "コマンドの制限時間（秒）", "مهلة الأمر (بالثواني)"],
        ["mxcOutput"] = ["Output limit per stream / MCP response (KiB)", "出力上限：各ストリーム／MCP 応答（KiB）", "حد المخرجات لكل تدفق / استجابة MCP ‏(KiB)"],
        ["mxcCheck"] = ["Check availability", "利用可否を確認", "التحقق من التوفر"],
        ["mxcProbe"] = ["Save and test isolation", "保存して隔離動作を確認", "حفظ واختبار العزل"],
        ["mxcDiagnostics"] = ["Protection diagnostics", "保護の診断", "تشخيص الحماية"],
        ["mxcLimits"] = ["Command time and UTF-8 output limits are enforced. The output budget applies separately to stdout, stderr and each MCP response. Desktop/clipboard isolation is requested on Windows/macOS, not Linux. This MXC API does not supply CPU or memory quotas.", "コマンドの時間と UTF-8 出力上限を適用します。上限は標準出力・標準エラー・各 MCP 応答に個別に適用されます。デスクトップ／クリップボードの隔離は Windows・macOS のみです。この MXC API は CPU・メモリ割当量を提供しません。", "تُفرض مهلة الأوامر وحدود مخرجات UTF-8 لكل من stdout وstderr وكل استجابة MCP على حدة. يُطلب عزل سطح المكتب والحافظة على Windows وmacOS، وليس Linux. لا توفر واجهة MXC هذه حصصًا للمعالج أو الذاكرة."]
    };
}
