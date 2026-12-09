# الصيانة التنبؤية للمبرّدات الصناعية

واجهة ASP.NET Core وSQL Server تستقبل قراءات المبرّدات وتربط نتائج الاستدلال بالتنبيهات وأوامر الصيانة. يستطيع المراجع إنشاء أمر من تنبيه وتعيينه لفنّي، ثم تسجيل الفحص واعتماد الأمر. يعمل العرض المحلي ببيانات اصطناعية ونموذج قواعد باسم `demo-v1`.

**English summary.** ChillerApi is a .NET 10 modular backend with durable SQL Server telemetry, historical CSV ingestion, paced replay, an ONNX model contract, SignalR updates, and an auditable maintenance workflow. The verification report records measured results and the field inputs still required.

## التشغيل على Windows

تحتاج إلى SDK ‏.NET 10 أو أحدث يدعم استهداف `net10.0`، وإلى SQL Server بمستوى توافق 130 فأعلى. يستخدم المثال مثيل SQL Server الافتراضي ومصادقة Windows. غيّر سلسلة الاتصال وفق مثيلك. شغّل الأوامر من جذر المشروع.

~~~powershell
dotnet restore ChillerApi.slnx
dotnet tool restore
dotnet build ChillerApi.slnx -c Release --no-restore

$env:ASPNETCORE_ENVIRONMENT = 'Development'
$env:ConnectionStrings__ChillerDb = 'Server=lpc:.;Database=ChillerApi;Integrated Security=True;Encrypt=Optional'
$bytes = New-Object byte[] 32
$rng = [System.Security.Cryptography.RandomNumberGenerator]::Create()
$rng.GetBytes($bytes)
$rng.Dispose()
$env:Auth__SigningKeyBase64 = [Convert]::ToBase64String($bytes)

dotnet run --project src/ChillerApi.Api -c Release --no-build -- migrate
$securePassword = Read-Host 'New administrator password (at least 14 characters)' -AsSecureString
$env:Bootstrap__Password = [System.Net.NetworkCredential]::new('', $securePassword).Password
dotnet run --project src/ChillerApi.Api -c Release --no-build -- bootstrap-admin admin
Remove-Item Env:Bootstrap__Password
dotnet run --project src/ChillerApi.Api -c Release --no-build -- --urls http://127.0.0.1:5083
~~~

استخدم `bootstrap-admin` مرة واحدة في قاعدة خالية من الحسابات. احفظ مفتاح التوقيع في مخزن أسرار عند الحاجة إلى جلسات تستمر عبر إعادة تشغيل الخادم. المثال يستخدم `Encrypt=Optional` لمثيل SQL المحلي.

في نافذة PowerShell ثانية، أدخل كلمة مرور حساب العرض الإداري ثم شغّل التحقق عبر HTTP. ينشئ السكربت بيانات تجريبية فريدة ويرجع رابط لوحة العرض ومعرّفات القراءة والتنبيه وأمر الصيانة المعتمد.

~~~powershell
$securePassword = Read-Host 'Local administrator password' -AsSecureString
$env:CHILLER_ADMIN_PASSWORD = [System.Net.NetworkCredential]::new('', $securePassword).Password
.\tools\Smoke.ps1 -BaseUrl http://127.0.0.1:5083
~~~

استخدم الرابط الناتج لتسجيل الدخول إلى لوحة العرض. استخدم `GET /openapi/v1.json` من جلسة موظف، أو جرّب [طلبات HTTP](tools/chiller.http). في طلب القياس الموضح هناك، فرق حرارة المياه المبرّدة **3.05 °C** وفرق الضغط **0.68 bar**. تعرض نتيجة التنبؤ حالة `MissingInputs` عند غياب مدخل مطلوب. راجع [عقود HTTP والصلاحيات](docs/api.md).

## ترحيلات قاعدة البيانات والاختبارات

~~~powershell
dotnet ef migrations list --project src/ChillerApi.Infrastructure --startup-project src/ChillerApi.Api
New-Item -ItemType Directory -Force artifacts | Out-Null
dotnet ef migrations script --idempotent --project src/ChillerApi.Infrastructure --startup-project src/ChillerApi.Api -o artifacts/chiller-migrations.sql

$env:CHILLER_TEST_SQL = 'Server=lpc:.;Integrated Security=True;Encrypt=Optional'
dotnet test ChillerApi.slnx -c Release --no-restore
~~~

يحتاج حساب الاختبارات إلى إنشاء قاعدة مؤقتة خاصة بالاختبار وحذفها. عند غياب `CHILLER_TEST_SQL` تُشغَّل اختبارات الوحدة ويعرض إطار الاختبار حالات SQL كاختبارات متخطاة.

## الاستيراد التاريخي وإعادة الإرسال

يقرأ `import` الملف على دفعات محدودة ويتطلب المنطقة الزمنية ورقم تشغيل ثابتاً. استخدام رقم التشغيل نفسه يسمح باستئناف الدفعات السابقة وتقرير التكرار. استخدم `UTC` إذا كانت هذه فرضية العرض المتفق عليها. تحوّل المنطقة الفعلية التوقيتات المحلية إلى UTC، ويُرفض توقيت محلي غامض أو غير صالح. يعرض الأمر أعداد السجلات المقبولة والمرفوضة والمكررة. يبقى مصدر `Historical` خارج طابور التنبؤ.

~~~powershell
$historyRun = [Guid]::NewGuid().ToString()
dotnet run --project src/ChillerApi.Api -c Release --no-build -- import 'C:\path\synthetic_sensor_data V2.csv' UTC $historyRun
dotnet run --project src/ChillerApi.Api -c Release --no-build -- import '.\tools\fixtures\sample.csv' UTC ([Guid]::NewGuid().ToString())
~~~

إعادة الإرسال إلى HTTP تستخدم دور `Simulator` مع أجهزة مُسجّلة ضمن نطاق الحساب. عيّن `CHILLER_COLLECTOR_TOKEN` إلى رمز وصول لهذا الحساب. أضف `CH_01` إلى نطاقه لإعادة إرسال ملف العينة. يبقى مخزن القراءات المؤقت على القرص بعد انقطاع الخدمة.

~~~powershell
$replayRun = [Guid]::NewGuid().ToString()
dotnet run --project src/ChillerApi.Simulator -c Release --no-build -- replay http://127.0.0.1:5083 .\artifacts\replay .\tools\fixtures\sample.csv UTC $replayRun 5 2
dotnet run --project src/ChillerApi.Simulator -c Release --no-build -- drain http://127.0.0.1:5083 .\artifacts\replay
~~~

يدعم الأمر `collect-demo <baseUrl> <spool> <deviceId> <periodSeconds> <count>` مصدر معدات محلياً يُرسل قياساً لحظياً عبر حساب `Collector` لجهاز أُجيزت له القراءات الحية. نقطة التمديد `IReadOnlyEquipment` مخصّصة لبروتوكول الموقع. راجع [دليل التشغيل داخل الشركة](docs/operations.md).

## تثبيت نموذج الفريق

يعمل `demo-v1` مع المصدر `Simulation`. يصدر مسار `Live` حالة `ModelUnavailable` إذا لم يوجد نموذج معتمد عند إدراج المهمة. يتطلب تثبيت نموذج ONNX ملفاً موثوقاً وبياناً يحدّد SHA-256 ووحدات المدخلات وترتيبها وتحويلاتها ونافذة العينات ونوع المهمة وأمثلة مخرجات الفريق. يتوفر [بيان الحقول](models/manifest.example.json).

1. انسخ الملف إلى الدليل الخاص `Models__Directory` على الخادم، واحسب بصمته بـ `Get-FileHash -Algorithm SHA256`.
2. أرسل البيان بدور `Admin` إلى `POST /api/v1/models`. يتحقق الخادم من البصمة وإصدار ONNX Runtime ويشغّل أمثلة تحقق الفريق.
3. فعّل الإصدار عبر `PUT /api/v1/models/active` مع `version` و`reason`. لإيقاف النموذج أرسل `version: null`. تحتفظ الوظائف المُدرجة بإصدارها طوال المحاولات.

المهايئ الحالي يستخدم مصفوفة `float32` بالأبعاد `[1, historyRows, featureCount]` ومخرج درجة مفردة بين 0 و1. يتطلب أي شكل آخر عقداً ومهايئاً من الفريق. أعِد اعتماد الأنماط والحدود مع بيانات Toshiba قبل التشغيل الميداني.

## المراجع داخل المشروع

- [المعمارية والرسومات العربية](docs/architecture.md)
- [التشغيل والنسخ الاحتياطي والحدود الأمنية](docs/operations.md)
- [الدليل العملي لعقود HTTP](docs/api.md)
- [نتائج الاختبارات وقياس الأداء](docs/verification.md)
