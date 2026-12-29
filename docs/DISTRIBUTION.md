# التوزيع والتثبيت (DISTRIBUTION)

> هذا المستند يشرح كيف صار المشروع "تطبيقاً قابلاً للإرسال": مثبّت واحد + معالج إعداد
> يهتم تلقائياً بكل ما يمكن أتمتته ويوجّه المستخدم في الخطوات التي تتطلب تفاعلاً.

## الناتجان (نسخة تطوير + نسخة نشر)

يُبنى التطبيق الآن بنسختين منفصلتين، وكلتاهما بنفس الكود:

| النسخة | المجلد | مثال | لمن؟ |
|---|---|---|---|
| نشر (stable) | `dist\release\` | `RobloxVPN-Setup-2.5.6.exe` | يُرسَل للناس |
| تطوير (dev) | `dist\dev\` | `RobloxVPN-Setup-2.5.7-dev.exe` | جهاز المطوّر فقط |

- النسخة المطوّرة تحمل لاحقة `-dev` وقناة تحديث `dev`؛ نسخة النشر بلا لاحقة وقناتها
  `stable`. الفحص التلقائي لا يخلط بينهما.
- الأمر: `.\build\publish-github.ps1 -Version 2.5.6 -Channel release` (ينشر إلى
  GitHub Releases في المستودع العام `hep9/RobloxVPN` — نفس مستودع الكود المصدري) أو
  `.\build\package.ps1 -Version 2.5.7-dev -Channel dev` (بناء نسخة تطوير محلية فقط).
- يخرج مع كل مثبّت: ملف `.sha256` وmanifest للقناة (`update-stable.json` أو
  `update-dev.json`).
- **قناة النشر (بدون خيار ملفات):** المصدر الافتراضي **مدمج في التطبيق** (v2.5.0+):
  `https://raw.githubusercontent.com/hep9/RobloxVPN/main/feed/update-<channel>.json`
  (أو `updateFeedUrl` إن ضُبط، ثم مجلد OneDrive القديم كاحتياط). التنزيل الأول من
  `https://github.com/hep9/RobloxVPN/releases/latest`. المصدر والإصدارات وقناة التحديث
  كلها في صفحة المستودع نفسها. لا يوجد «اختيار ملف»
  في الواجهة. الإشعار مختصر («يوجد/لا يوجد تحديث») ويبدأ التثبيت فقط بضغط المستخدم.
  التفاصيل في [UPDATES.md](UPDATES.md).
- **نسختان لا تُثبَّتان معاً على نفس الجهاز:** كلتاهما تستخدم نفس حساب
  `RobloxEnv` وخدمة `RobloxVpnGuard` و`C:\ProgramData\RobloxVPN` ونفق
  `WireGuardTunnel$RobloxVPN`، لذلك تثبيت نسخة تطوير فوق نسخة نشر (أو العكس)
  يستبدلها. الملفان يبقيان منفصلين للتوزيع.

## نسخة النشر (مثال)

```
dist\release\RobloxVPN-Setup-2.4.1.exe
```

- ملف واحد (Inno Setup)، حجمه ~8–10 MB.
- مثبّت لكل المستخدمين (per-machine)، يتطلب صلاحيات مدير، ويعمل على Windows 10 2004+
  وWindows 11 بنسخة **x64** فقط.
- لا يحتوي أي مفتاح VPN خاص ولا كلمة مرور. إعداد WireGuard يُستورد على جهاز كل مستخدم
  بشكل منفصل.
- المثبّت غير موقّع رقمياً (لا يوجد شهادة code-signing)، لذا قد يُظهر Windows SmartScreen
  تحذير "Windows protected your PC"؛ اختر **More info → Run anyway**.

## ما الذي يتم تلقائياً؟ وما الذي يوجَّه فيه المستخدم؟

| البند | من ينفّذه | ملاحظات |
|---|---|---|
| نسخ التطبيق + اختصارات + إلغاء تثبيت | المثبّت | `C:\Program Files\RobloxVPN` |
| .NET 10 Desktop Runtime (x64) | المثبّت (تنزيل تلقائي عند النقص) | SHA-256 مثبّت في سكربت Inno |
| Visual C++ 2022 Redistributable (x64) | المثبّت (تنزيل تلقائي عند النقص/القدم) | يُثبَّت فقط إن لم يكن إصدار 14.30+ |
| WireGuard for Windows 1.1.1 | المثبّت (MSI مضمّن، تثبيت صامت) | `wireguard-amd64-1.1.1.msi` |
| Microsoft Edge WebView2 Runtime | المثبّت (مضمّن، صامت عند النقص) | للمتصفح الداخلي |
| إنشاء حساب `RobloxEnv` + كلمة مرور قوية + DPAPI | المعالج (تلقائي) | حساب قياسي معطّل في الخمول |
| إنشاء البروفايل ومجلدات البرنامج + ACLs | المعالج (تلقائي) | `C:\ProgramData\RobloxVPN` للسستم/المديرين فقط |
| `settings.json` والقيم الافتراضية | المعالج (تلقائي) | دول الخليج محظورة كخروج VPN |
| خدمة الحارس `RobloxVpnGuard` | المعالج (تلقائي) | LocalSystem، Delayed-Auto للاسترداد فقط |
| تقسيم AllowedIPs + DNS + Keepalive | المعالج (تلقائي) | عند استيراد `.conf` |
| إنشاء خدمة النفق `WireGuardTunnel$RobloxVPN` | المعالج (تلقائي) | Manual، لا تبدأ مع الإقلاع |
| اختبار VPN (handshake + خروج + بلد غير محظور) | المعالج (تلقائي) | يجرّب عناوين Endpoint البديلة في التعليقات |
| تنزيل مثبّت Roblox الرسمي وتشغيله بحساب RobloxEnv | المعالج (تلقائي) | قد يحتاج نقرة Install إن ظهرت النافذة |
| ملف WireGuard `.conf` (حساب Proton مجاني) | **المستخدم** (موجّه) | شرح مطابق لصفحة WireGuard configuration: اسم الملف، Windows، الخيارات الافتراضية، خادم غير خليجي (مثل US-FREE#79)، Create |
| تحديث التطبيق لاحقاً | قناة النشر + زر تحديث صغير أسفل اليسار + إشعار تلقائي | manifest من GitHub (`hep9/RobloxVPN`) مدمج في التطبيق، بلا إعداد للمستخدم (أو `updateFeedUrl` إن ضُبط)؛ الإشعار «يوجد/لا يوجد تحديث»؛ «تحديث الآن» يتحقق من SHA-256 ثم يثبّت ذاتياً؛ لا يوجد خيار اختيار ملف؛ التفاصيل في [UPDATES.md](UPDATES.md) |
| مساهمة تقديرية (اختياري) | زر أعلى الرئيسية → نافذة دعم عربية → Ko-fi | `ko-fi.com/muhannadrobloxvpn`؛ لا يؤثر على الحماية |
| ضبط المتصفح الافتراضي لحساب RobloxEnv | **المستخدم** (اختياري، موجّه) | Windows UCPD يمنع الأتمتة؛ البديل Edge معزول أيضاً |
| تسجيل الدخول إلى Roblox | **المستخدم** (موجّه) | يفتح المتصفح داخل حساب RobloxEnv |

### ترتيب المعالج

1. **التهيئة التلقائية** — الحساب، السر، الإعدادات، الخدمة. (تلقائي)
2. **VPN** — استيراد `.conf` ← تطبيع ← اختبار. (الاستيراد تلقائي بعد اختيار الملف)
3. **Roblox** — تنزيل المثبّت الرسمي وتشغيله لحساب RobloxEnv. (تلقائي)
4. **المتصفح الافتراضي** — خطوة تفاعلية اختيارية (تبديل المستخدم ← Settings ← Default apps).

المعالج نفسه متاح دائماً من زر **الإعدادات** في المشغّل (إصلاح/إعادة إعداد). لا يحتوي
على خطوة "تسجيل الدخول إلى Roblox"؛ التشغيل والدخول من الواجهة الرئيسية بعد اكتمال الإعداد
(زر **تأمين وتشغيل Roblox**).

## كيف يعمل مثبّت Inno

- `packaging\RobloxVPN.iss`:
  - `PrepareToInstall`: يتحقق إن كانت هناك جلسة نشطة (`state\session.json`) ويسأل المستخدم،
    يثبّت المتطلبات الناقصة (تحميل .NET/VC عبر `DownloadTemporaryFile` مع SHA-256،
    WireGuard MSI وWebView2 المضمّنان)، ثم يوقف الحارس/النفق وعمليات المشغّل قبل النسخ.
  - `[Files]`: `stage\app\*` (Launcher/Cli/Guard/Browser/scripts/Audio + LICENSE +
    THIRD_PARTY_NOTICES + USER_GUIDE).
  - `[Run]` (اختياري في صفحة Finish): `RobloxVpn.Launcher.exe --setup`.
  - `[UninstallRun]`: `scripts\Uninstall-RobloxVpn.ps1` (إيقاف/إزالة الخدمات، إزالة WFP،
    إزالة النفق، حذف `C:\ProgramData\RobloxVPN`). الحساب `RobloxEnv` وبيانات Roblox تبقى.
  - اللغتان: English + Arabic (RTL) من ملفات Inno.

## كيف يعمل المعالج (Core)

`src\RobloxVpn.Core\SetupService.cs` + `VpnConfigHelper.cs` + `EnvironmentAccount.cs`:

- **ProvisionAsync**: يتحقق من عدم وجود جلسة نشطة، يقيّد صلاحيات المجلدات
  (SYSTEM + Administrators عبر SID)، ينشئ/يصلح الحساب (NetUserAdd +
  NetLocalGroupAddMembers + CreateProfile)، يولّد كلمة مرور قوية عند الحاجة ويحفظها
  DPAPI، يكتب/يحدّث `settings.json`، يثبّت/يشغّل خدمة الحارس عبر
  `Install-GuardService.ps1`، ويصلح خدمة النفق إن وُجد ملف VPN. العملية idempotent.
- **ImportVpnConfigAsync**: يطبّع الإعداد (قسّم AllowedIPs إلى نصف مسارات، أضف DNS إن
  لزم، اضبط Keepalive=25، أزل مفاتيح wg-quick غير المدعومة على ويندوز)، يتحقق من
  الحقول الإلزامية (PrivateKey/Address/PublicKey/Endpoint)، يرفض أكثر من Peer، يكتب
  الملف بأمان (ACL)، يحدّث الإعدادات، وينشئ/يصلح خدمة النفق.
- **TestVpnAsync**: يصبح مالك جلسة مؤقتة (heartbeat)، يبدأ/ينهي جلسة عبر الحارس، يختبر
  الـ handshake والـ egress وبلد الخروج (قائمة المحظورات). إن وجد عناوين Endpoint بديلة
  في تعليقات الـ Peer يجرّبها بالترتيب، ويُبقي العنوان الناجح. عند الفشل يعيد الملف
  الأصلي.
- **InstallRobloxAsync**: ينزّل `RobloxPlayerInstaller.exe` الرسمي من
  `https://www.roblox.com/download/client` (أو يستخدم ملفاً محلياً/نسخة cache)، يوقف
  الحارس، يفعّل RobloxEnv، يشغّل المثبّت بحساب RobloxEnv، ينتظر ظهور
  `RobloxPlayerBeta.exe` حتى 10 دقائق، ثم يعطّل الحساب ويعيد تشغيل الحارس.
- **Begin/CompleteBrowserAssociationAsync**: يوقف الحارس، يفعّل RobloxEnv بكلمة مرور
  مؤقتة سهلة الكتابة، يسجّل ProgId المتصفح الداخلي في HKCU لذلك الحساب عبر
  `Register-EnvironmentBrowser.ps1`، ثم بعد انتهاء المستخدم يعيد كلمة مرور قوية ويحدّث
  DPAPI ويعطّل الحساب ويعيد الحارس.
- **GetSnapshot/IsSetupRequired**: مشغّل يستخدمه للانتقال إلى المعالج عند نقص الإعداد.

## بناء المثبّت

### المتطلبات على جهاز البناء

- .NET 10 SDK (للبناء والنشر framework-dependent).
- PowerShell 5.1.
- Inno Setup 6.7.4: يُنزّل ويُثبّت تلقائياً بواسطة `build\package.ps1` إن لم يوجد
  `ISCC.exe` (أو ثبّته يدوياً من <https://jrsoftware.org/isdl.php>).
- ملفات `vendor\`:
  - `vendor\wireguard\wireguard-amd64-1.1.1.msi` (مضمّن في المشروع)
  - `vendor\webview2\MicrosoftEdgeWebview2Setup.exe` (مضمّن في المشروع)
- إنترنت وقت البناء لتنزيل Inno إن لزم (لا يُضمَّن .NET/VC في المثبّت؛ يُنزّلان على
  جهاز المستخدم عند الحاجة).

### الأمر

```powershell
cd <your-checkout>\RobloxVPN
# نشر إصدار مستقر (يبني ويرفع إلى GitHub Releases + feed/update-stable.json)
powershell -NoProfile -ExecutionPolicy Bypass -File .\build\publish-github.ps1 -Version 2.5.0 -Channel release
# نشر/بناء نسخة التطوير (Pre-release + feed/update-dev.json)
powershell -NoProfile -ExecutionPolicy Bypass -File .\build\publish-github.ps1 -Version 2.5.1 -Channel dev
# بناء فقط بلا نشر
powershell -NoProfile -ExecutionPolicy Bypass -File .\build\package.ps1 -Version 2.5.1 -Channel dev
```

الناتج: `dist\release\RobloxVPN-Setup-2.5.0.exe` و`dist\dev\RobloxVPN-Setup-2.5.1-dev.exe`
مع `.sha256` وmanifest للقناة. `publish-github.ps1` ينشئ/يستخدم GitHub Release ويرفع
المثبّت و`.sha256` ويثبّت الـmanifest في `feed/` على فرع `main` ثم يتحقق من الوصول
العام. يحتاج توكن GitHub في `GITHUB_TOKEN` (أو `-Token`) ولا يخزّنه في المشروع.
بعد كل commit قد يتأخر ظهور الـmanifest عبر `raw.githubusercontent.com` ~5 دقائق
(كاش CDN). السكربت القديم `release.ps1` (نسخ إلى OneDrive) باقٍ كاحتياط.

`build\package.ps1` ينشر:
- `Launcher`, `Cli`, `Guard`, `Browser` بشكل framework-dependent x64
  (`-r win-x64 --self-contained false`) إلى `stage\app` مع تمرير الإصدار إلى التجميع
  (`-p:Version=<version>`).
- ينسخ `scripts\*.ps1` (منها `Update-RobloxVpn.ps1` أداة التحديث الذاتي)
  و`AudioDeviceCmdlets` و`LICENSE` و`THIRD_PARTY_NOTICES.md` و`docs\USER_GUIDE.md`
  إلى `stage\app`.
- يستدعي `ISCC.exe /DMyAppVersion=<version> /DMyAppVersionInfo=<numeric>
  /DMyOutputDir=<channel dir> packaging\RobloxVPN.iss`.
- يكتب `update-stable.json` أو `update-dev.json` بجانب المثبّت (يحوي SHA-256 والحجم
  ونص الإصدار، والرابط نسبي لاسم الملف بجانبه).

لإعادة استخدام ملفات النشر السابقة: `-SkipPublish`. لبناء الحزم فقط دون المثبّت:
`-SkipInstaller`.

### الإصدارات والترقيات

- `AppId` ثابت في `packaging\RobloxVPN.iss`؛ **لا تغيّره** حتى تتعرّف الترقيات على
  التثبيت القديم وتستبدله بدلاً من تثبيت نسخة ثانية.
- حدّث `-Version` عند كل إصدار؛ `build\package.ps1` يشتق `VersionInfoVersion` الرقمي
  من الإصدار (مثلاً `2.4.1-dev` ← `2.4.1.0`) ويمرّره إلى Inno.
- `build\package.ps1` ينشر الإصدار الجديد فوق `C:\Program Files\RobloxVPN` الموجود،
  يوقف الحارس/المشغّل، ولا يمس `C:\ProgramData\RobloxVPN` أو حساب RobloxEnv أو Roblox.

## أمان التوزيع

- **لا توزّع `C:\ProgramData\RobloxVPN\config\RobloxVPN.conf`** ولا
  `secrets\env-password.dpapi` ولا نسخة `backup-*`: الأولى تحتوي مفتاح WireGuard الخاص،
  والثانية سر الحساب.
- المثبّت لا يحتوي أي منهما. كل مستخدم ينشئ/يستورد إعداد VPN الخاص به.
- لا تشارك ملف `.conf` (يحتوي PrivateKey). Proton المجاني يتيح لكل مستخدم تنزيل إعداد
  خاص بحسابه.
- التطبيق لا يغيّر جدار حماية Windows العام ولا يمنع إنترنت المضيف في أي حالة.

## حدود معروفة / ما لم يُختبر بعد

**ما تم التحقق منه على جهاز التطوير (2026-12-28):**
- ترقية المثبّت الصامتة فوق التثبيت القديم (PASS، أكثر من مرة).
- إزالة كاملة (Uninstaller) ثم إعادة تثبيت ثم `Launcher --setup` بتهيئة تلقائية من لا شيء
  (ProgramData/ACL/الحساب/السر/settings/خدمة الحارس) ثم استعادة إعداد VPN والإعدادات (PASS).
  الإزالة أبقت RobloxEnv وRoblox كما هو مقصود.
- `tests\Test-Setup.ps1` (30/0) و`tests\Test-AssociationFlow.ps1` (16/0).
- إعادة إنشاء خدمة النفق + استيراد + اختبار VPN (US) وfallback Endpoint.
- `tests\Test-Isolation.ps1` على v2.1: 133 فحصاً بفشل شبكي عابر واحد، ثم توقف بسبب
  انقطاع Proton. كود WFP/الحارس لم يتغير؛ البناء السابق PASS 133/0.
**ما لم يُختبر بعد:**
- **تثبيت على جهاز نظيف فعلاً** (بلا .NET 10 Desktop Runtime، بلا WireGuard، بلا
  WebView2، بلا حساب RobloxEnv، بلا Roblox). لذلك مسار التنزيل التلقائي لـ .NET/VC++
  داخل Inno، وتثبيت WireGuard/WebView2، وإنشاء الحساب من الصفر، وتثبيت Roblox من
  الصفر لم تُشغَّل مجتمعة على جهاز واحد. **هذا هو أهم اختبار متبقٍ قبل التوزيع الواسع.**
  (تم اختبار إنشاء حساب وهمي بالكامل، وكشف .NET، وتنزيل مثبّت Roblox، وتفعيل الحساب
  والبروفايل منفردة.)
- **تسجيل الدخول/اللعب في Roblox** عبر المعالج يحتاج مستخدماً حقيقياً.
- **الخطوة التفاعلية للمتصفح الافتراضي** (تبديل المستخدم ← Settings ← Default apps)؛
  تم اختبار بدء/إنهاء الجلسة المؤقتة وتسجيل ProgId في NTUSER.DAT الدائم والدوران
  والاستعادة و`verify-assoc`.
- **Windows 10** (الاختبار كله على Windows 11 build 26300).
- **توفّر مزوّد VPN:** عناوين الخوادم المجانية تتغيّر وقد تتوقف عن الاستجابة. يحتاج كل
  مستخدم إعداد WireGuard صالحاً من سيرفر يعمل؛ إن فشل الاختبار يستورد إعداداً جديداً.
  التطبيق لا يحاول تبديل Endpoint تلقائياً أثناء الجلسات العادية (الإعداد/الاختبار فقط
  يفعل ذلك).
- **إعادة تشغيل Windows حقيقية** بعد v2.1.
- **التنظيف الجديد `{app}` في `[UninstallDelete]`** لم يُعَد اختباره بدورة إزالة أخرى.
- **.NET 10 (LTS):** التطبيق يستهدف `net10.0-windows` ويستخدم .NET 10 Desktop Runtime
  10.0.16 (يُنزّله المثبّت عند الحاجة مع التحقق من SHA-256).
- **WireGuard for Windows 1.1.1** مضمّن؛ إن تغيّرت واجهة تثبيت النفق مستقبلاً يجب تحديث
  السكربتات.
- تبقى حدود العزل الأصلية (ليس VM، ICMP، DNS عالمي أثناء الجلسة، مدير محلي موثوق،
  مزوّد VPN موثوق).
- المثبّت غير موقّع (SmartScreen). التوقيع الرقمي يتطلب شهادة code-signing.
