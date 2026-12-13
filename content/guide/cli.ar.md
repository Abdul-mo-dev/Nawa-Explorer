# سطر الأوامر الأصلي والأتمتة

الأمر `nawa` ملف تنفيذي C#/.NET يستخدم محركات المستندات والوكيل وخدمات الملف الشخصي نفسها في سطح المكتب الأصلي. لا تحتاج واجهة Nawa أو CLI إلى Node أو npm أو Rust أو بيئة متصفح. قد تتطلب خوادم MCP الخارجية وبرامج تشغيل النماذج المحلية التي تضبطها برامج خاصة بها. تستخدم عمليات استيراد Office محللات C# الأصلية.

## التشغيل

من المصدر استخدم .NET 10 SDK داخل مجلد standalone. توفر الحزمة المنشورة `nawa.exe` على Windows أو `nawa` على الأنظمة المدعومة الأخرى.

```powershell
dotnet run --project src/Nawa.Cli/Nawa.Cli.csproj -- help
dotnet run --project src/Nawa.Desktop/Nawa.Desktop.csproj -- "C:\Work\Report.docx"
```

من مجلد النشر على Windows شغّل CLI المرفق بواسطة `.\cli\nawa.exe help`، أو أضف مجلد `cli` إلى PATH. يبقى تطبيق سطح المكتب `Nawa.exe`.

تفتح معاملات سطح المكتب الملفات الموجودة بعد بدء التشغيل. تفترض الأمثلة التالية وجود CLI في PATH. ضع المسارات المحتوية مسافات بين علامتي اقتباس. يعيد `--json` حالة وتفاصيل أو خطأ منظمًا، وتذهب التشخيصات والموافقات إلى الخطأ القياسي. Ctrl+C يطلب الإلغاء.

## قراءة الملفات وإنشاؤها

```powershell
nawa info "C:\Work\Report.docx" --json
nawa read "C:\Work\Report.docx" --json
nawa extract "C:\Work\Report.pdf" --json
nawa guide sheets --json
nawa check "C:\Work\Report.docx" --json
nawa create --type markdown --out "C:\Work\Summary.md" --content "# ملخص"
```

يعرض info الصيغة والمراجعة والتحذيرات والإمكانات، ويعيد read النص والبنية والمعرّفات الثابتة. يعيد extract مقاطع بمواقع مصادرها وOCR حين يتوفر. guide هو مرجع العمليات الفعلية؛ استخدمه قبل التعديل. check يفحص قابلية قراءة البنية وثبات البايتات ولا يثبت المظهر أو صحة المعلومات.

يقبل create النوع `--type` والمسار `--out` وعنوانًا اختياريًا `--title`، ونصًا من `--content` أو `--from`، ودفعة `--ops`. لا يستبدل ملفًا موجودًا. الأنواع docs وsheets وslides وpdf وmarkdown وhtml وtext، ويجب أن يطابقها الامتداد.

## تطبيق دفعة عمليات

احفظ مصفوفة العمليات في ملف UTF-8 مثل `edit.json`:

```json
[{"operation":"append_paragraph","args":{"text":"الخلاصة التي تمت مراجعتها"}}]
```

عاين ثم احفظ نسخة:

```powershell
nawa docs apply "C:\Work\Report.docx" --ops edit.json --dry-run --json
nawa docs apply "C:\Work\Report.docx" --ops edit.json --out "C:\Work\Report-reviewed.docx" --json
```

يقبل `--ops` ملفًا أو JSON مباشرًا أو `-` للإدخال القياسي. تنجح الدفعة كاملة في الذاكرة قبل حفظ واحد. dry-run لا يغير القرص. بدون `--out` تُكتب النتيجة إلى المصدر، ويمكن فرض بصمة SHA-256 التي راجعتها بواسطة `--expected-file-revision`. استبدال نسخة موجودة يتطلب `--overwrite`. اختصارات الصيغ docs وsheet وslides وpdf.

## التصدير

```powershell
nawa docs export "C:\Work\Report.docx" --out "C:\Work\Report.pdf" --json
nawa slides export "C:\Work\Deck.pptx" --out "C:\Work\Deck.pdf"
nawa sheet export "C:\Work\Sales.xlsx" --out "C:\Work\Sales.csv" --sheet "Sheet1"
```

يحدد الامتداد PDF أو TXT أو CSV أو TSV، ويمكن استخدام `--format` صراحة. تصيير PDF الأصلي يدعم Word والجداول والشرائح وPDF والصور. التصدير المفصول يحتاج معرّف ورقة واحدة أو اسمها كما يظهر في read. أضف `--formulas` فقط إذا كانت الصيغ نفسها هي المطلوب. يرفض التصدير مسار المصدر وأي ملف ناتج موجود. راجع التحذيرات وافتح الناتج لفحص التخطيط.

## الملف الشخصي والوكيل والتحليلات

يشغّل `nawa chat "المهمة المطلوبة"` الوكيل الحقيقي وينتظر إكماله. يمكن تحديد `--model` و`--conversation` و`--workspace` و`--skills id,id` و`--reasoning` و`--profile`. يجب إعداد نموذج محادثة. تحتاج أعمال الأدوات موافقة فردية في الطرفية؛ الإدخال المحوّل يرفض الموافقات، ولا تتحول موافقة سابقة إلى إذن دائم.

بدون `--profile` يُستخدم `NAWA_DATA_DIR` إن ضُبط، وإلا مجلد `NawaStandalone` نفسه في بيانات التطبيقات المحلية (`%LOCALAPPDATA%\NawaStandalone` على Windows). أوامر الملفات وحدها لا تفتح ملفًا شخصيًا أو تقفله. تُقفل عمليات الملف الشخصي ذلك الملف حصريًا؛ أغلق سطح المكتب إذا كان يستخدمه. على Linux/macOS تحتاج الخزنة المشفرة `NAWA_VAULT_PASSWORD` أو إدخالًا مخفيًا في طرفية تفاعلية. لا تضع كلمة المرور في معاملات الأمر. تبقى موافقة الجهاز مطبقة لعمليات الملف الشخصي في Windows Release.

تُحفظ تعديلات المستندات غير المحفوظة التي تركها أمر ملف شخصي كنقاط استعادة عند انتهاء العملية طبيعيًا، لتستعيدها في سطح المكتب. لا يحفظ ذلك الأصل أو يستبدله؛ اطلب حفظًا صريحًا عندما تحتاج ملفًا نهائيًا.

يوفر `nawa analytics` الأوامر catalog وdataset وquery وstatistics وsql وpreviewImport وimport وexport وremove. استخدم `--args request.json`. ابدأ بالمعاينة وراجع البصمة والعينة ومعرّفات الأعمدة وأنواعها والثقافة ومعنى الصف. يعتمد import في استدعاء طرفية منفصل الشكل التالي:

```json
{
  "source":{"path":"C:\\Work\\sales.csv","headerRow":1},
  "review":{
    "sourceHash":"انسخ بصمة المصدر الذي راجعته",
    "reviewed":true,
    "grain":"عملية بيع واحدة لكل صف",
    "columns":[{"id":"c1","name":"معرّف البيع","type":"text"}],
    "invalidValues":"reject"
  }
}
```

يعيد import فحص المصدر مقابل البصمة قبل اعتماد التعريف الصريح. معرّفات المعاينة مؤقتة داخل عملية واحدة؛ لا تستخدم معرّفًا من استدعاء CLI انتهى. يمكن إجراء preview/commit داخل جلسة MCP واحدة مستمرة. انظر [التحليلات](knowledge-analytics).

`nawa api method --args request.json` وصول موثوق للمستخدم المحلي إلى واجهات التطبيق. لا يُعرض كأداة MCP عامة غير محدودة. استخدم chat بدل api chat.send لانتظار الإكمال والموافقات. لا يتحكم CLI في تبويبات غير محفوظة بسطح مكتب يعمل بالفعل.

## خادم MCP

```powershell
nawa mcp --root "C:\Work"
nawa mcp --root "C:\Work" --allow-write
```

الخادم عبر stdio يوفر أدوات المستندات وأدلة العمليات. الافتراضي للقراءة فقط، و`--allow-write` إذن عند بدء التشغيل داخل الجذور المثبتة. يضيف `--profile` أدوات تحليل ذات نطاق مصادر. لا يستطيع العميل تغيير الجذور أو تمكين الكتابة بمعامل أداة. راجع [MCP](mcp) للإعداد والإلغاء والحدود.

## أتمتة دمج المراسلات

استخدم قالب Word يحتوي على حقول **MERGEFIELD** فعلية. استورد المستلمين من CSV أو TSV أو XLSX، وراجع أسماء الأعمدة والقيم، ثم عاين سجلًا واحدًا قبل التصدير. تعيد المعاينة ملف DOCX بترميز base64 وبصمة الملف المصدر دون كتابة ملف وجهة أو تغيير القالب.

```powershell
nawa mailmerge import "C:\Work\people.xlsx" --sheet "Recipients" --json
nawa mailmerge preview "C:\Work\Letter.docx" --record recipient.json --json
nawa mailmerge export "C:\Work\Letter.docx" --records recipients.json --out "C:\Work\Letters.docx" --expected-file-revision REVIEWED_SHA256 --json
nawa mailmerge export "C:\Work\Letter.docx" --records recipients.json --out "C:\Work\Letters.zip" --mode archive --expected-file-revision REVIEWED_SHA256 --json
```

يحتوي `recipient.json` على كائن واحد مثل `{"Name":"Amina"}`، ويحتوي `recipients.json` على مصفوفة من هذه الكائنات. استخدم بصمة المصدر التي أعادتها المعاينة أو القراءة في `--expected-file-revision`؛ يتوقف التصدير إذا تغيّر القالب. ينشئ الوضع combined ملف DOCX واحدًا، بينما ينشئ archive ملف ZIP يضم DOCX مستقلًا لكل مستلم. الحد الأقصى 1,000 سجل، ويجب اختيار اسم وجهة جديد. لا تُرسل رسائل بريد ولا يُستبدل القالب. يحدد `--delimiter` حرف فصل واحدًا عند الاستيراد.

يتيح خادم MCP الأدوات المحددة `mailmerge_import` و`mailmerge_preview` و`mailmerge_export`. الاستيراد والمعاينة للقراءة فقط؛ ويحتاج التصدير إلى منح `--allow-write` عند تشغيل العملية ووجهة ضمن المجلدات المسموحة وبصمة تمت مراجعتها. في المحادثة، يطلب الوكيل موافقة لكل تصدير ويسجل الناتج ضمن الملفات المتاحة للتحقق الصريح.

## تتبّع مراجع صيغ الجداول

استخدم `read` للحصول على معرّف ورقة العمل، ثم افحص الخلايا التي تعتمد عليها الصيغة مباشرة أو الصيغ التي تشير إلى خلية معينة:

```powershell
nawa sheet trace "C:\Work\Sales.xlsx" --sheet "1" --cell "D6" --direction precedents --json
nawa sheet trace "C:\Work\Sales.xlsx" --sheet "1" --cell "B2" --direction dependents --json
```

التتبّع عملية قراءة فقط. يعيد الخلايا والنطاقات المشار إليها ومراجعة المصدر، مع تحذيرات عن المراجع الديناميكية أو غير المدعومة. لا يعرض شبكة الاعتماد على أنها مكتملة إذا تعذر حل بعض المراجع. تعمل أداة MCP الأصلية `sheet_trace` ضمن المجلدات المصرح بها نفسها؛ ويمكن تمرير `expectedFileRevision` لربط النتيجة بالمحتوى الذي راجعته. تتطلب أداة الوكيل `trace_spreadsheet_formula` أيضًا مراجعة المستند. تتوفر العملية نفسها في سطح المكتب بجانب عناصر التحكم في الصيغ.
