<p align="center">
  <img src="docs/assets/roshield-logo-256.png" width="140" height="140" alt="ROshield logo">
</p>

# ROshield — عزل حساب Roblox على ويندوز

[![License: MIT](https://img.shields.io/badge/License-MIT-green.svg)](LICENSE)
[![Latest release](https://img.shields.io/github/v/release/hep9/RobloxVPN?label=download&color=blue)](https://github.com/hep9/RobloxVPN/releases/latest)
[![Platform](https://img.shields.io/badge/platform-Windows%2010%2F11%20x64-0078D6.svg)](https://github.com/hep9/RobloxVPN/releases/latest)

**ROshield** برنامج مفتوح المصدر (MIT) يشغّل Roblox الرسمي — ومعه متصفح داخلي اختياري — داخل حساب ويندوز محلي مستقل اسمه `RobloxEnv`. اتصال هذا الحساب يطلع عن طريق نفق WireGuard فقط، وفلاتر Windows Filtering Platform (WFP) تقفل عليه أي اتصال ثاني. إنترنت جهازك العادي وشبكتك المحلية ما تنحجب بقفل عام.

ROshield هو الاسم الظاهر الجديد للأداة (سابقًا Roblox VPN). أسماء التشغيل الداخلية — مجلد `RobloxVPN`، الخدمة `RobloxVpnGuard`، النفق `WireGuardTunnel$RobloxVPN`، وبروتوكول التحديث — بقيت كما هي عمداً حتى ترقّي النسخ المثبّتة القديمة مكانها بدون ما تفقد إعداداتها.

الكود المصدري والإصدارات وقناة التحديث كلها في هذا المستودع، وما فيه مستودع تحميل ثاني.

## التحميل والتثبيت

**آخر إصدار مستقر:** <https://github.com/hep9/RobloxVPN/releases/latest>

| القناة | لمن | وين |
|---|---|---|
| stable | الكل | [أحدث إصدار](https://github.com/hep9/RobloxVPN/releases/latest) — رقم نسخة بدون لاحقة |
| dev | للمجربين | [كل الإصدارات](https://github.com/hep9/RobloxVPN/releases) — نسخة تجريبية تنتهي بـ `-dev` |

1. حمّل `ROshield-Setup-<version>.exe` وشغّله بصلاحيات المسؤول.
2. المثبّت غير موقّع، فـSmartScreen ممكن يحذّرك. اضغط **More info** ثم **Run anyway**. تقدر تتأكد من SHA-256 المنشور.
3. امشِ على معالج الإعداد: حساب `RobloxEnv` → استيراد إعداد WireGuard → تثبيت Roblox → متصفح افتراضي اختياري.
4. اضغط الزر الأخضر **Start protection** يشغّل VPN ويعزل `RobloxEnv`، وبعدها زر **Start Roblox** من البطاقة أو القائمة الجانبية. إغلاق البرنامج أو المشغّل ينهي الجلسة.

> ما فيه مفاتيح VPN جاهزة. تستورد ملف WireGuard `.conf` حقك أنت (مثلاً من خطة Proton VPN المجانية).

دليل المستخدم بالعربي: [docs/USER_GUIDE.md](docs/USER_GUIDE.md) · التوزيع: [docs/DISTRIBUTION.md](docs/DISTRIBUTION.md) · التحديثات: [docs/UPDATES.md](docs/UPDATES.md)

## وش يسوي

- يسوي حساب ويندوز قياسي مستقل `RobloxEnv` ويديره.
- يشغّل Roblox (والمتصفح الداخلي لو اخترته) تحت `RobloxEnv` بس.
- أول ما تبدأ جلسة حماية، خدمة `RobloxVpnGuard`:
  1. تعطّل حساب البيئة وتقتل أي عملية قديمة تابعة له.
  2. تشغّل نفق WireGuard (خدمة النفق `Manual` وما تشتغل مع الإقلاع).
  3. تتحقق من مصافحة النفق (handshake) ومن أن دولة الخروج مسموحة.
  4. تضيف فلاتر WFP لحساب `RobloxEnv`: TCP/UDP يطلع بس من واجهة النفق، مع السماح بـloopback اللي Roblox يحتاجه.
  5. تفعّل الحساب وتعلن الجلسة `Active`.
- وقت الجلسة، DNS ما يطلع إلا من النفق. فلاتر DNS وقواعد منع ICMPv4/ICMPv6 echo (ping) دائمة وتشتغل fail-closed: لو الحارس انهار تبقى مكانها لين يرجع وينظّف بعد التأكد أن ما فيه عملية لـ`RobloxEnv`. وقتها ممكن يتوقف DNS/ping حق جهازك مؤقتاً. منع ICMP على الجهاز كله لأن WFP ينسب ردود echo لـSYSTEM.
- إذا سكّرت البرنامج، أو خرج Roblox، أو طاح النفق، أو وقف/انهار الحارس، أو قام الجهاز بحالة قديمة، الحارس ينظّف: يوقف البيئة، يعطّل الحساب، يشيل فلاتر WFP، يوقف النفق، ويصفّي الحالة. أي فشل في الجلسة يكون fail-closed على `RobloxEnv`.

### النظرة العامة

```
جهازك (أنت، مسؤول) — إنترنتك وشبكتك المحلية عادي
  ├─ RobloxVpn.Launcher (WinForms) / RobloxVpn.Cli (صاحب الجلسة)
  │       نبضة المالك (heartbeat) + طلبات JSON في C:\ProgramData\RobloxVPN\state\ipc
  ▼
RobloxVpnGuard (خدمة ويندوز، LocalSystem، تشغيل مؤجل للاسترجاع)
  ├─ تشغّل/توقف WireGuardTunnel$RobloxVPN (Manual)
  ├─ تفعّل/تعطّل RobloxEnv (مفعّل بس وقت Active)
  ├─ تضيف/تشيل عزل WFP لكل حساب + DNS من النفق فقط
  ├─ تراقب نبضة المالك، مصافحة النفق، فلاتر WFP، وخروج VPN
  └─ تعالج نفسها وتنظّف عند الفشل/الإيقاف/الإغلاق/الانهيار
       ├─ RobloxPlayerBeta / RobloxIsoBrowser (تحت RobloxEnv)
       └─ نفق WireGuard → مزوّد VPN → دولة خروج مسموحة
```

التفاصيل: [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md) و[docs/SECURITY.md](docs/SECURITY.md).

## تجربة المستخدم

صاحب المشروع يجرّب كل نسخة بنفسه مع كل تحديث. شهادته بتاريخ 2026-12-30 (تجربة مستخدم، مو قياس مستقل):

> «أنا جربت دحين آخر نسخة وكانت مرة كويسة يعني ما واجهت أي مشكلة فيه. زائد إنه من بداية المشروع إلى الآن مع كل التحديثات ما اضطريت أسوي حساب جديد ولا مرة — البرنامج حافظ على حسابي مخفي عن الإنترنت الخليجي مية في المية.»

## الأمان والحالة الحالية

كون المشروع مفتوح المصدر ما يعني إنه آمن تلقائياً. هذي الأشياء اللي تقدر تتأكد منها:

- **الكود كله موجود هنا.** ما فيه ملفات مغلقة أو مبهمة. مكتبات الطرف الثالث والأدوات المرفقة أصلية، وبصماتها في `vendor/SHA256SUMS.txt` و`third_party/SHA256SUMS.txt`.
- **مراجعة الكود من المشرف منشورة:** [docs/SECURITY_AUDIT.md](docs/SECURITY_AUDIT.md) — فلاتر WFP، خدمة الحارس، التحقق من VPN، المحدّث، وسكربتات التغليف PowerShell، مع اللي انصلح واللي باقي.
- **توقيع التحديثات:** manifests موقّعة بـEd25519 بمفتاح عام مثبّت، مع صلاحية ومنع downgrade وإلغاء وتدوير مفاتيح. المفتاح الخاص محمي بمفتاح Windows CNG (TPM على جهاز المشرف). [docs/UPDATE_SIGNING.md](docs/UPDATE_SIGNING.md).
- **تحصينات في الكود الحالي:** فحص Authenticode لمثبّت Roblox وملف Roblox التنفيذي و`wg.exe`، SHA-256 إلزامي لتحديثات البرنامج، بصمات/توقيعات مثبّتة لأدوات البناء، ملكية وACL آمنة لـProgramData مع حماية reparse/TOCTOU، تحقق صارم من IPC الحارس، منع ICMP echo على مستوى الجهاز، فلاتر DNS دائمة، مسح عمليات الحساب بالـSID قبل شيل الحماية، كشف تلاعب WFP/ICMP يتحقق من الإجراء والوزن والشروط مو بس الاسم، هوك توقيع Authenticode للمثبّت (لسه يحتاج شهادة CA)، بناء deterministic مع provenance موقّع، و.NET 10 LTS.
- **تقارير آخر فحص أمان:** [docs/security-verification/v2.5.22-dev.md](docs/security-verification/v2.5.22-dev.md) (آخر dev)، و[v2.5.20-dev.md](docs/security-verification/v2.5.20-dev.md)، و[v2.5.18.md](docs/security-verification/v2.5.18.md) و[v2.5.19-dev.md](docs/security-verification/v2.5.19-dev.md) — مع الأدلة المنقّحة.

آخر نتائج معروفة على النسخة المنشورة (2026-12-30، stable v2.5.18 — ومصدر dev v2.5.19-dev هو نفسه):

| الاختبار | النتيجة |
|---|---|
| Build + PowerShell syntax | PASS |
| Security unit tests (non-admin) | 24 PASS / 0 FAIL / 1 SKIP (الـskip يحتاج Admin) |
| Authenticode self-test | PASS (شهادة تجريبية self-signed — ليست شهادة CA موثوقة) |
| verify-release | PASS — 17 فحصاً، 0 فشل، 0 ملاحظات |
| تثبيت المرشح + إطلاق Roblox الحقيقي + الاختبارات المرتفعة (NoLeak / FinalVerification / Isolation / FailClosed / Setup / AssociationFlow) | NOT TESTED على هذه النسخة |

بعد إعادة التسمية إلى ROshield أُضيف اختبارا توافق في `tests/security` (هوية بروتوكول التحديث، رابط الـfeed، وقبول اسم المثبّتين)؛ المجموعة الحالية (non-admin) تعطي **26 PASS / 0 FAIL / 1 SKIP**. كود 2.5.18 القديم نفسه (المبني من `7683f44`) قُبل لديه المثبّت الجديد وmanifest موقّع بالمفتاح الإنتاجي (`rvpn-26b7af5c`) في اختبار محلي.

**تحديث dev (2027-01-02): v2.5.22-dev** — نفس كود `2.5.21-dev` اللي عند صاحب المشروع (بدون تغيير سلوك)، مع الشعار الجديد وصوره. زر التحديث اتفحص حقيقي عبر GitHub: `2.5.21-dev` لاقى `2.5.22-dev` في الفيد، نزّله، تحقق من SHA-256، ثبّته ورجع فتح `2.5.22-dev`. جولة الأزرار الكاملة على `2.5.22-dev` نجحت **10/10** (تحديث، دعم، تحقق خامل ومحمي، إعدادات، تشغيل الحماية، المتصفح، Roblox، إيقاف البيئة). بعد رجوع مزوّد VPN نجحت إعادة اختبارات FailClosed وSetup 30/30 وAssociationFlow 16/16، وIsolation 140/141 (الفشل الوحيد في أداة عدّ netsh؛ `wfp-count` يؤكد 18 فلتر persistent قبل وبعد قتل الحارس). التفاصيل في [docs/security-verification/v2.5.22-dev.md](docs/security-verification/v2.5.22-dev.md).

المشروع **مش مُتحقق بالكامل**. فيه بنود لسه NOT TESTED: تثبيت المرشح محلياً، إطلاق Roblox الحقيقي مع نافذة المحدّث، الاختبارات المرتفعة، إعادة تشغيل حقيقية، قطع الطاقة (ملغى بقرار المستخدم)، تثبيت على جهاز نظيف، شهادة CA موثوقة، مثبّت reproducible، مراجعة أمنية خارجية، وتسجيل دخول/لعب/voice Roblox في اختبار آلي. المصفوفة الكاملة في [docs/FINAL_VERIFICATION.md](docs/FINAL_VERIFICATION.md).

### حدود لازم تعرفها

- هذي ليست VM. العزل على مستوى الحساب + WFP + WireGuard.
- مسؤول الجهاز المحلي (Admin) موثوق. ما تحمي من Admin خبيث، ولا اختراق kernel، ولا برمجية تشتغل كـSYSTEM، ولا مزوّد VPN خبيث.
- عزل الملفات بالـACL، مو VM: `RobloxEnv` يقدر يقرأ الملفات العامة (مثل درايف مشترك)، لكن ما يقدر يقرأ بروفايل المستخدم حقك ولا أسرار `C:\ProgramData\RobloxVPN` (ACL حق SYSTEM/Administrators).
- إنترنت جهازك يمر عبر النفق وقت الجلسة (مسارات WireGuard النصفية على مستوى الجهاز كله). شبكتك المحلية على-link تبقى مباشرة، وملفات جدار الحماية العامة أبداً ما تنحول لـBlock.
- DNS/ICMP على مستوى الجهاز fail-closed وقت الحماية. لو الحارس مات، ممكن DNS/ping يتوقفوا مؤقتاً لين يرجع التنظيف (TCP للمضيف يظل شغال).
- المثبّت غير موقّع (تحذير SmartScreen)، والتوقيع الرقمي يحتاج شهادة CA.
- الصوت/voice chat: حساب البيئة يستخدم أجهزة الصوت الافتراضية في ويندوز. بعض إعدادات المايك جابت انقطاع في voice chat مع الجهاز الافتراضي. [docs/TROUBLESHOOTING.md](docs/TROUBLESHOOTING.md).
- ما أُختبر على جهاز نظيف تماماً من الصفر (.NET، WireGuard، WebView2، حساب `RobloxEnv`، Roblox).
- إعادة التشغيل الحقيقية، الاستقرار الطويل، برامج الحماية الخارجية، والاختبار الاختراقي مو مغطاة بالكامل. [docs/TESTING.md](docs/TESTING.md).
- المشروع غير تابع لـRoblox Corporation ولا معتمد منها.

## المتطلبات

- ويندوز 10 (إصدار 2004 أو أحدث) أو ويندوز 11، x64.
- صلاحيات المسؤول (المشغّل يطلبها، والحارس يشتغل LocalSystem).
- ملف WireGuard `.conf` من مزوّد VPN عندك (مثلاً Proton VPN). ما فيه مفاتيح ولا ملفات VPN في المستودع ولا المثبّت؛ كل واحد يستورد إعداده.
- إنترنت وقت الإعداد لتنزيل المتطلبات لو ناقصة: مثبّت البرنامج ينزّل .NET 10 Desktop Runtime وVC++ 2015–2022 x64 بس إذا مو موجودين، ويشيل معه WireGuard MSI وWebView2 bootstrapper.
- حساب Roblox. المعالج ينزّل ويثبّت Roblox الرسمي داخل `RobloxEnv`.

## ميزات ثانية

- **معالج إعداد من الصفر:** حساب/سر/إعدادات/تثبيت خدمة الحارس، استيراد WireGuard وتطبيعه، اختبار VPN، تنزيل وتثبيت Roblox، وربط المتصفح الافتراضي اختيارياً.
- **تطبيع إعداد WireGuard:** يفصل `0.0.0.0/0, ::/0` إلى مسارات نصف افتراضية (`0.0.0.0/1, 128.0.0.0/1, ::/1, 8000::/1`)، يضيف `PersistentKeepalive = 25`، ويخلي DNS المزوّد أولاً ثم يضيف DNS احتياطي عام (`1.1.1.1, 1.0.0.1`). الحارس يرفض أي إعداد فيه مسار `/0`.
- **سياسة دولة الخروج:** التفعيل يفشل إذا دولة الخروج في `forbiddenEgressCountries` (الافتراضي: `SA, AE, KW, QA, BH, OM, YE, IQ, IR`؛ تتبدّل في `settings.json`).
- **مشغّل single-instance:** لو شغّلته مرة ثانية يركّز على النافذة الموجودة.
- **تحديثات تلقائية:** يقرأ `feed/update-stable.json` أو `feed/update-dev.json` من هذا المستودع، يتحقق من الحجم وSHA-256، ويثبّت بصمت بس بطلب منك وفي وقت الخمول، ثم يعيد التشغيل.
- **متصفح داخلي اختياري** (RobloxIsoBrowser، WebView2) يقدر يكون المتصفح الافتراضي لـHTTP/HTTPS لحساب `RobloxEnv`. لو تركته، متصفح الحساب الافتراضي يظل مغطّى بنفس عزل WFP.
- **CLI للتشخيص والاسترجاع:** `status`, `guard-status`, `setup-info`, `import-vpn`, `test-vpn`, `disarm`, `cleanup`, `wfp-hold`, `update-check` وغيرها.
- **المثبّت والأدلة ثنائية اللغة** (عربي/إنجليزي، RTL)، ودليل المستخدم بالعربي.
- **تحقق من التحميل:** كل إصدار يجي مع `.sha256` وmanifest تحديث موقّع Ed25519 فيه الحجم وSHA-256.
- **فحص توقيع مثبّت Roblox:** المثبّت (المنزّل أو المختار محلياً) لازم يحمل توقيع Authenticode صالح من Roblox Corporation قبل تشغيله.

## للمطورين

### البناء من المصدر

المتطلبات: .NET 10 SDK (المشاريع تستهدف `net10.0-windows`)، وWindows PowerShell 5.1 لسكربتات التغليف، وإنترنت لـNuGet. لبناء المثبّت: Inno Setup 6.7.4 (سكربت `build/package.ps1` ينزّله ويثبّته لو ما لقاه) وحزمة NuGet `Microsoft.Web.WebView2` 1.0.4443.33.

```powershell
git clone https://github.com/hep9/RobloxVPN.git
cd RobloxVPN
dotnet build src\RobloxVPN.sln -c Release
```

المخرجات في `src\*\bin\Release\net10.0-windows\`. تحذير `MSB3277` من `RobloxIsoBrowser` (WindowsBase) غير مرتبط بالفشل.

### بناء المثبّت

```powershell
# نسخة dev محلية
powershell -NoProfile -ExecutionPolicy Bypass -File .\build\package.ps1 -Version 2.5.19-dev -Channel dev

# نسخة stable محلية
powershell -NoProfile -ExecutionPolicy Bypass -File .\build\package.ps1 -Version 2.5.18 -Channel release
```

المخرجات في `dist\dev\` أو `dist\release\` بصيغة `ROshield-Setup-<version>.exe` مع `.sha256` وmanifest القناة (`update-dev.json` / `update-stable.json`). مجلدات `stage\` و`dist\` مخرجات بناء وما تُرفع للمستودع.

### نشر إصدار (للمشرفين)

`build\publish-github.ps1` يبني المثبّت (أو يستخدم الموجود مع `-SkipBuild`)، ينشئ/يحدّث GitHub Release في هذا المستودع، يرفع الأصول، ويكتب manifest التحديث في `feed/update-stable.json` أو `feed/update-dev.json` على `main`. يقرأ توكن GitHub من `-Token` أو `GITHUB_TOKEN` أو `GH_TOKEN` أو متغير البيئة حق المستخدم، وما يخزّنه في المستودع. رابط قناة التحديث المدمج:

```
https://raw.githubusercontent.com/hep9/RobloxVPN/main/feed/
```

المستودع الوحيد اللي يتحدّث هو `hep9/RobloxVPN`: الـfeed يُكتب على `main` والمثبّتات في الـReleases. المرآة القديمة `hep9/RobloxVPN-Releases` تقاعدت في 2026-12-30 وما عاد السكربت يكتب لها (`-LegacyRepo` افتراضه فارغ).

```powershell
$env:GITHUB_TOKEN = "<your-token>"
powershell -NoProfile -ExecutionPolicy Bypass -File .\build\publish-github.ps1 -Version 2.5.18 -Channel release
```

> النشر قرار مقصود. لا تنشر إصدار أو feed من CI أو بالغلط؛ الـfeed هو قناة تحديث كل النسخ المثبّتة.

### الاختبارات

سكربتات الاختبار PowerShell وتحتاج صلاحيات مرتفعة، وتشتغل على جهاز مثبّت عليه البرنامج وعنده إعداد WireGuard شغال.

- `tests/Test-FailClosed.ps1` — فحص WFP fail-closed: خروج البيئة عبر النفق يشتغل، ويفشل لما يوقف النفق، بينما إنترنت المضيف/بوابته/DNS/HTTPS/LAN تظل شغالة.
- `tests/Test-Isolation.ps1` — دورة حياة الحارس كاملة: خمول، جلسة محمية، إيقاف عادي، قتل المالك، إيقاف النفق، تعطيل الأدابتر، إيقاف الخدمة، قتل الحارس + إعادة تشغيل SCM، وloopback IPC حق `RobloxEnv`.
- `tests/Test-Setup.ps1` — لقطة الإعداد، idempotent provisioning، تطبيع الإعداد، تنزيل مثبّت Roblox، فحص الربط.
- `tests/Test-AssociationFlow.ps1` — بدء/إنهاء ربط متصفح البيئة.
- `tests/security` (C# console) — اختبارات الوحدات بدون Admin: حماية filesystem reparse/TOCTOU، التحقق من توقيع Ed25519 والتدوير والصلاحية، وختم seed التوقيع بـWindows CNG (software/TPM).
- `tests/Test-FinalVerification.ps1` + `tests/Test-Reboot.ps1` — سيناريوهات P0 المرتفعة (مسح SID، DNS exfiltration بمقابس مباشرة مع الحارس ميت، تلاعب WFP/جدار الحماية، blackhole للـendpoint، reboot/قطع طاقة مرحلتين)، مع `tests/Test-AuthenticodeSigning.ps1` و`build/verify-release.ps1` (بدون تغيير).
- `tests/Test-NoLeak.ps1` — فحص pktmon بالتقاط الحزم: إيقاف النفق، قتل WireGuard، انهيار الحارس مع بقاء الحمايات الدائمة، ICMPv4/v6، DNS، التشغيل قبل الجهوزية، والحفاظ على اتصال المضيف. [docs/NO_LEAK_TESTING.md](docs/NO_LEAK_TESTING.md).

**لا تشغّل هذي الاختبارات أثناء جلسة Roblox/متصفح شغالة**؛ توقف وتعيد تشغيل الحارس والنفق وحساب البيئة، وتحتاج إعداد VPN شغال. التفاصيل والفجوات المعروفة: [docs/TESTING.md](docs/TESTING.md).

## الاسترجاع

```powershell
$cli = 'C:\Program Files\RobloxVPN\Cli\RobloxVpn.Cli.exe'

& $cli disarm            # إيقاف الجلسة، إزالة العزل، إيقاف النفق
& $cli cleanup           # تنظيف طارئ، ما يحتاج DPAPI
& $cli guard-status      # مرحلة الحارس، عدد الفلاتر، الدولة، المالك
& $cli status            # لقطة كاملة للحماية/VPN/الحارس/البيئة

Restart-Service RobloxVpnGuard   # الاسترجاع عند الإقلاع يشتغل تلقائياً
```

- `scripts\Set-KillSwitch.ps1` القديم صار restore-only: `-Mode Arm` يرفض يشتغل. يرجع جدار الحماية/DNS حق المضيف من النسخ القديمة ثم ينادي `RobloxVpn.Cli.exe cleanup`.
- إذا إنترنت المضيف شكلها محجوبة: وقّف `WireGuardTunnel$RobloxVPN` وتأكد أن `AllowedIPs` مقسومة إلى مسارات `/1` مو `/0`.
- تأكد أن بروفايلات جدار الحماية العامة سليمة:

```powershell
Get-NetFirewallProfile | Select-Object Name,DefaultOutboundAction   # Allow
Get-NetFirewallRule -Group 'RobloxVPN' -ErrorAction SilentlyContinue # empty
```

المزيد: [docs/TROUBLESHOOTING.md](docs/TROUBLESHOOTING.md).

## هيكل المستودع

| المسار | المحتوى |
|---|---|
| `src/RobloxVpn.Core` | مكتبة مشتركة: عزل WFP، مدير VPN، الإعداد، خدمة التحديث، المنسّق، أدوات native |
| `src/RobloxVpn.Guard` | خدمة `RobloxVpnGuard` (آلة الحالة، IPC، المراقبة، الاسترجاع) |
| `src/RobloxVpn.Launcher` | مشغّل WinForms، اللوحة، معالج الإعداد، نافذة التحديث |
| `src/RobloxVpn.Cli` | عميل الأوامر والتشخيص |
| `src/RobloxIsoBrowser` | متصفح WebView2 اختياري لحساب البيئة |
| `build/` | سكربتات التغليف والنشر على GitHub |
| `packaging/` | سكربت Inno Setup |
| `scripts/` | تثبيت/إصلاح/إزالة الخدمة، إعداد البيئة، مساعد التحديث |
| `tests/` | اختبارات PowerShell المرتفعة واختبارات WFP |
| `docs/` | المعمارية، الأمان، الإعداد، الاختبار، التشخيص، التحديثات، دليل المستخدم |
| `docs/assets/` | شعار ROshield المعتمد (128 / 256 / 512 / 1024) — والأيقونة متعددة الأحجام في `src/RobloxVpn.Launcher/Assets/app.ico` |
| `feed/` | manifests التحديث (`update-stable.json`, `update-dev.json`) |
| `third_party/` | وحدة AudioDeviceCmdlets (MIT) ورخصتها |
| `vendor/` | redistributables أصلية للتغليف: WireGuard MSI، wgcf، WebView2 bootstrapper |

مسارات وقت التشغيل/التثبيت:

| المسار | الغرض |
|---|---|
| `C:\Program Files\RobloxVPN\` | الملفات التنفيذية، السكربتات، الرخص، دليل المستخدم |
| `C:\ProgramData\RobloxVPN\config\settings.json` | إعدادات غير سرية (محلية — لا تنشرها) |
| `C:\ProgramData\RobloxVPN\config\RobloxVPN.conf` | إعداد WireGuard **سري** (فيه المفتاح الخاص) |
| `C:\ProgramData\RobloxVPN\secrets\env-password.dpapi` | كلمة سر حساب البيئة محمية بـDPAPI (**سرية**) |
| `C:\ProgramData\RobloxVPN\state\` | حالة الجلسة، النبضات، ملفات IPC |
| `C:\ProgramData\RobloxVPN\logs\app.log` | سجل البرنامج/الحارس |

## روابط التوثيق

- [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md) — المكوّنات، بروتوكول الجلسة، تفاصيل WFP، التوجيه، المراقبة.
- [docs/SECURITY.md](docs/SECURITY.md) — نموذج التهديد، الضمانات، المقايضات، المخاطر المتبقية.
- [docs/THREAT_MODEL.md](docs/THREAT_MODEL.md) — الأصول، حدود الثقة، المهاجمون داخل/خارج النطاق، المخاطر المتبقية.
- [docs/FINAL_VERIFICATION.md](docs/FINAL_VERIFICATION.md) — مصفوفة PASS / FAIL / NOT TESTED لـP0/P1/P2.
- [docs/security-verification/v2.5.18.md](docs/security-verification/v2.5.18.md) و[v2.5.19-dev.md](docs/security-verification/v2.5.19-dev.md) — تقارير آخر فحص أمان وأدلتها.
- [docs/SECURITY_AUDIT.md](docs/SECURITY_AUDIT.md) — مراجعة كود المشرف: WFP، الحارس، VPN، المحدّث، التغليف.
- [docs/VULNERABILITY_REPORT.md](docs/VULNERABILITY_REPORT.md) — حالة التحصين (FIXED / PARTIALLY FIXED / UNRESOLVED) وأدلتها.
- [docs/NO_LEAK_TESTING.md](docs/NO_LEAK_TESTING.md) — فحص "Proof of No Leak" بالتقاط الحزم وسيناريوهاته.
- [docs/UPDATE_SIGNING.md](docs/UPDATE_SIGNING.md) — تواقيع Ed25519، المفتاح المثبّت، والتدوير.
- [docs/REPRODUCIBLE_BUILDS.md](docs/REPRODUCIBLE_BUILDS.md) — الأدوات، lock files، provenance موقّع، حدود الـreproducibility.
- [docs/EXTERNAL_SECURITY_REVIEW.md](docs/EXTERNAL_SECURITY_REVIEW.md) — نطاق/موجز المراجعة الخارجية (ما طُلبت بعد).
- [docs/VERIFYING_RELEASES.md](docs/VERIFYING_RELEASES.md) — التحقق من التحميل بـSHA-256 أو البناء من المصدر.
- [docs/SETUP.md](docs/SETUP.md) — إعادة البناء، النشر اليدوي، تجهيز إعداد WireGuard، التحقق.
- [docs/DISTRIBUTION.md](docs/DISTRIBUTION.md) — المثبّت، المعالج، التغليف، أمان التوزيع.
- [docs/UPDATES.md](docs/UPDATES.md) — قناة التحديث عبر GitHub والنشر.
- [docs/USER_GUIDE.md](docs/USER_GUIDE.md) — دليل المستخدم النهائي (عربي).
- [docs/TESTING.md](docs/TESTING.md) — كيف تشغّل الاختبارات، التوقعات، البنود المفتوحة.
- [docs/TROUBLESHOOTING.md](docs/TROUBLESHOOTING.md) — فحوصات الصحة، الاسترجاع، الأعطال الشائعة.
- [docs/RESEARCH_AND_DECISIONS.md](docs/RESEARCH_AND_DECISIONS.md) — أبحاث التصميم والنهج المرفوضة.
- [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md) — مكوّنات الطرف الثالث ورخصها.

## المساهمة والرخصة

المساهمات والـissues مرحّب بها. لا ترفع أبداً إعدادات VPN (`.conf`) أو `settings.json` أو أسرار DPAPI أو سجلات أو مثبّتات أو `bin/`/`obj/`/`stage/`/`dist/` أو أدلة اختبار خاصة بجهازك. أي تغيير في كود العزل/الحارس لازم يتغطى باختبارات `tests/` وتتحدّث الوثائق المرتبطة. مشاكل الأمان تُبلَّغ عنها خاص عبر تبويب **Security** → **Report a vulnerability** (شوف [SECURITY.md](SECURITY.md)).

MIT — شوف [LICENSE](LICENSE). مكوّنات الطرف الثالث في [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).

**ROshield مشروع مستقل وغير تابع لـRoblox Corporation ولا معتمد منها ولا مدعوم منها.** "Roblox" علامة تجارية لـRoblox Corporation. استخدام Roblox يخضع لشروط Roblox، واستخدام أي مزوّد VPN يخضع لشروط المزوّد.

---

## English summary

**ROshield** is an open-source (MIT) Windows tool that runs the official Roblox Player (and an optional built-in WebView2 browser) inside a separate local Windows account, `RobloxEnv`. Traffic from that account is allowed out only through a WireGuard tunnel, with per-account Windows Filtering Platform (WFP) filters. Your normal host internet and LAN are not blocked by a global firewall kill switch. Source, releases and the update feed all live in this repository. ROshield is the new public name (formerly Roblox VPN); internal runtime names — the `RobloxVPN` folders, the `RobloxVpnGuard` service, the tunnel and the update protocol — stay unchanged so existing installations upgrade in place.

**Download:** <https://github.com/hep9/RobloxVPN/releases/latest> — stable releases have a plain version number; pre-releases end in `-dev`. No VPN keys are bundled: import your own WireGuard `.conf` (for example from Proton VPN's free plan). The installer is not Authenticode-signed, so SmartScreen may warn.

**What it does:** creates and manages `RobloxEnv`; launches Roblox under it; starts the tunnel (the tunnel service stays Manual and never autostarts); verifies handshake and exit country; installs WFP filters that allow `RobloxEnv` TCP/UDP only via the tunnel interface plus loopback; keeps DNS tunnel-only. DNS filters and ICMPv4/ICMPv6 echo blocks are persistent and fail-closed while protected. If the session ends, the tunnel fails, or the guard stops/crashes, the guard sweeps `RobloxEnv` processes by SID before removing protections, disables the account and stops the tunnel.

**Security status (2026-12-30, v2.5.18):** build and PowerShell syntax PASS; security unit tests as non-admin 24 PASS / 0 FAIL / 1 SKIP; Authenticode self-test PASS (self-signed, not a trusted CA); `verify-release` PASS (17 checks, 0 failures). On this release the candidate install, the real Roblox launch with an updater window, and the elevated suites (NoLeak, FinalVerification, Isolation, FailClosed, Setup, AssociationFlow) are NOT TESTED. The project is **not fully verified**: clean-machine install, trusted-CA Authenticode, reproducible installer, real reboot/power-cut, scripted Roblox login/gameplay/voice, and independent external review remain NOT TESTED. Reports and sanitized evidence: [docs/security-verification/v2.5.18.md](docs/security-verification/v2.5.18.md), [docs/FINAL_VERIFICATION.md](docs/FINAL_VERIFICATION.md).

**Maintainer's hands-on report (2026-12-30, user-reported):** the project owner tested the latest build and reports no problems; across the project's whole history and every update they never had to create a new account, and the program kept their account hidden from the Gulf internet.

**Requirements:** Windows 10 (2004+) or 11 x64, administrator rights, your own WireGuard config, a Roblox account. The installer fetches the .NET 10 Desktop Runtime and VC++ 2015–2022 x64 only when missing and embeds the WireGuard MSI and WebView2 bootstrapper.

**Build:** install the .NET 10 SDK, then `dotnet build src\RobloxVPN.sln -c Release`. Package with `build\package.ps1` (Inno Setup 6.7.4 is downloaded if missing); publish with `build\publish-github.ps1` (reads a GitHub token from the user environment; never stored). The built-in update feed is `https://raw.githubusercontent.com/hep9/RobloxVPN/main/feed/`. The old `hep9/RobloxVPN-Releases` mirror is retired; only `hep9/RobloxVPN` is written.

**Limits:** this is not a VM. A local administrator is trusted, filesystem isolation is ACL-based, the installer is unsigned, host DNS/ICMP may stay briefly blocked after a guard crash until recovery, and several scenarios above remain untested. Docs: [docs/SECURITY.md](docs/SECURITY.md), [docs/TESTING.md](docs/TESTING.md), [docs/TROUBLESHOOTING.md](docs/TROUBLESHOOTING.md), [docs/USER_GUIDE.md](docs/USER_GUIDE.md)).

**License:** MIT. Not affiliated with, endorsed by, or sponsored by Roblox Corporation.
