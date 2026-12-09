# عقود HTTP

جميع مسارات الأعمال تحت `/api/v1`. يستخدم المسار `/health` فحصاً عاماً موجزاً للاتصال بالقاعدة، ويُتاح ملف OpenAPI على `/openapi/v1.json` لحسابات الموظفين. ترسل الطلبات المحمية `Authorization: Bearer <accessToken>`. يمكن تسجيل الدخول وتجديد الرمز دون رمز وصول. ينتهي رمز الوصول بعد 15 دقيقة، ويُستبدل رمز التجديد عند استخدامه، ويُلغى التسجيل عند الخروج.

| المصدر | النطاق |
| --- | --- |
| Live | هوية Collector وجهاز مُصرّح للقياسات الحية. يحذف العميل حقل runId. |
| Simulation | هوية Simulator وتصريح للجهاز. يثبت الخادم ملكية runId لحساب واحد. |
| Historical | أمر محلي يستقبل CSV بمنطقة زمنية صريحة ويستخدم runId للاستئناف. تبقى تسميات التدريب في جداول منفصلة. |

تقبل القراءات وقتاً بصيغة ISO 8601 وإزاحة مثل `Z` أو `+02:00`، وتخزّنه بمرجع UTC. اضبط `schemaVersion` على 1. الوحدات في أسماء DTO والتعريفات. يُحسب فرق مياه التبريد المبرّدة من الداخل ناقص الخارج، وانخفاض الضغط من `chilledPressureBar - loadPressureBar`. توثّق الحقول الأصلية للبرج الموضعين Before وAfter، ويُعتمد معنى الاتجاه في الموقع.

| المسار | الدور والنتيجة |
| --- | --- |
| POST /auth/login, /auth/refresh, /auth/logout | الجلسة المؤهلة. إصدار زوج رموز أو إلغاؤه. |
| GET /users, POST /users, PUT /users/{id}/roles, GET /audit-logs | Admin. تحديث الصلاحيات يُبطل الجلسات الحالية. تعني قائمة الأدوار الفارغة تعطيل الحساب. |
| GET /chillers, /chillers/{id}, /chillers/{id}/status | الموظفون. يسجل Admin الجهاز أو يعدّله عبر POST أو PUT. |
| POST /telemetry, /telemetry/batch | Collector أو Simulator ضمن نطاق أجهزته. القراءة السليمة ترجع 202 بعد الحفظ، وقد ترجع القراءة المحجوزة 202 مع سبب الحجز وjobId فارغ. |
| GET /chillers/{id}/readings, /readings/latest، و GET /readings/{id} | الموظفون. اقرأ بحسب المصدر والتشغيل. |
| GET /faults, /chillers/{id}/faults | الموظفون. تتضمن الاستجابة المصدر وحالة التحقق. |
| GET /predictions, /predictions/{id}, /chillers/{id}/predictions | الموظفون. تعرض النتيجة الحالة وإصدار النموذج ونوع المهمة عند توفره. |
| POST /chillers/{id}/predict, GET /prediction-jobs/{id} | يطلب المراجع المعالجة. يقرأ الموظف حالة المهمة. يمكن لمرسل القراءة متابعة إيصال ضمن نطاقه. |
| GET /alerts و /alerts/{id} | الموظفون. يرسل المراجع PATCH إلى acknowledge أو resolve. يتطلب resolve سبباً. |
| GET /work-orders و /work-orders/{id} | المراجع وViewer للقراءة العامة. يرى Technician الأوامر المعيّنة له. |
| POST /work-orders و PATCH /work-orders/{id}/{action} | ينشئ Admin أو Manager أو Engineer الأمر؛ يراجعونه ويعينونه. يبدأ الفني العمل المعيّن له ويكمله. |
| GET /dashboard/summary و /reports/performance و /reports/faults و /reports/maintenance | الموظفون مع تطبيق نطاق عرض أوامر الصيانة. |
| GET /models, POST /models, PUT /models/active, GET /prediction-jobs/dead-letter, POST /prediction-jobs/{id}/retry | Admin. سجل اعتماد النماذج وإعادة المهام المتعثرة. |

التقارير وواجهة التاريخ تعرضان حدوداً زمنية ونطاقاً واضحاً. القراءة التاريخية تتطلب `from` و`to` لعرض فترة قديمة، ويستخدم `to` كحد مستبعد. حد تاريخ القراءات وتقرير الأداء 31 يوماً، وحد تقريري الأعطال والصيانة 366 يوماً. تدعم تقارير الأداء الحاويات `15min` و`hour` و`day`. الحد الافتراضي للصفحة 50 والحد الأقصى 200. يستخدم التاريخ `nextCursor` مع نفس المعاملات، وتستخدم معظم القوائم الأخرى `before` المبني على آخر معرف.

كل دفعة تُقبل بحد 100 عنصر وحجم طلب 256 KiB. في الدفعة الصحيحة نحوياً يُحفظ كل عنصر في معاملته، وتحتوي استجابة 200 على رقم العنصر وحالته وإيصاله إن وُجد. يمكن إعادة إرسال الدفعة بعد انقطاع الاتصال واسترداد نفس الإيصالات. مفاتيح قراءة واحدة تجمع المصدر ورقم التشغيل والجهاز ووقت الرصد. إعادة الإرسال بقيم مختلفة لنفس المفتاح ترجع 409.

~~~json
{
  "readingId": 217,
  "jobId": "9baf3c41-08f9-426e-b4de-5e21eb2b9a42",
  "correlationId": "0HNDMR9VLPHLB:00000003",
  "jobStatusUrl": "/api/v1/prediction-jobs/9baf3c41-08f9-426e-b4de-5e21eb2b9a42",
  "quarantineReason": null
}
~~~

ترجع الأخطاء بصيغة Problem Details ومعرف `traceId`. تستخدم 400 للمدخلات غير الصالحة، و401 للهوية المفقودة أو المنتهية، و403 للصلاحية المرفوضة، و404 للمورد الغائب أو المخفي عن صاحب الطلب، و409 للتعارض أو النسخة القديمة، و413 للطلب الكبير، و422 لقواعد منع الانتقال، و429 لتجاوز المعدل. قد يُرفق `Retry-After` عند الحاجة إلى إعادة المحاولة.

~~~json
{
  "title": "Conflict",
  "status": 409,
  "detail": "This reading identity already has a different payload.",
  "traceId": "0HNDMR9VLPHLB:00000004"
}
~~~

في انتقالات العمل أرسل `version` الحالية. يستخدم `assign` حقل `assigneeId`، ويستخدم `complete` حقول `actions` و`parts` و`observations`. استخدم `inspectionPassed` و`faultVerified` و`reason` للاعتماد. يطلب `rework` فحصاً فاشلاً وسبباً، ويطلب `cancel` سبباً.

يوصل SignalR على `/hubs/operations` الموظفين المصادق عليهم فقط. يستدعي العميل `Subscribe(source, runId, device)` ويتلقى `OperationsChanged` ويحذف التكرار حسب `eventId`. استخدم Bearer في ترويسة النقل. استرجع النتيجة المحفوظة عبر REST بعد إعادة الاتصال. تنطبق إشعارات هذه النسخة على اتصالات مضيف API نفسه.
