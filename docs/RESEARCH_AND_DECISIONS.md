# البحث والقرارات الهندسية

> **تحديث v2 — 2026-12-27.** الأقسام أدناه التي تصف "قفل جدار الحماية العام"
> (`DefaultOutboundAction = Block`) و"Cloudflare WARP" **تاريخية** ولا تمثل الحل الحالي.
> القرارات النافذة الآن:
>
> 1. **سبب حادثة قطع المضيف:** القفل العام كان يضبط ملفات تعريف جدار الحماية الثلاثة على
>    Block؛ عند فشل/إيقاف النفق بقي المضيف محجوباً. أُزيل هذا النهج بالكامل (حُذف
>    `FirewallManager.cs`، وسكربت `Set-KillSwitch.ps1` أصبح استعادة فقط). لا يُسمح بإعادة
>    `DefaultOutboundAction = Block`.
> 2. **العزل الحالي:** WFP على مستوى حساب `RobloxEnv` فقط:
>    - 8 فلاتر دائمة: TCP/UDP مسموح فقط عبر واجهة النفق (`IP_LOCAL_INTERFACE` = LUID)،
>      ومحظور في غيرها (شرط `ALE_USER_ID` لـSID الحساب).
>    - 2 فلتر loopback دائم (IPv4/IPv6): سماح اتصالات loopback المحلية فقط (مطلوب لـRoblox
>      IPC؛ بدونه يفشل Roblox بـ`Failed to download or apply critical settings`).
>    - 8 فلاتر DNS مؤقتة (غير دائمة، مملوكة لمقبض محرك WFP لدى الحارس): DNS منفذ 53 مسموح
>      عبر النفق فقط ومحظور خارجه. DNS Client يرسل باسم SYSTEM فلا يمكن لـWFP تمييز
>      المستخدم؛ لذلك يُمرَّر DNS عالمياً أثناء الجلسة. عند موت الحارس تختفي الفلاتر
>      المؤقتة فيعود DNS المضيف فوراً.
> 3. **WireGuard for Windows:** نفق أحادي الـPeer فيه `AllowedIPs` حرفي `0.0.0.0/0` أو
>    `::/0` يشغّل kill-switch ضمنياً يحجب LAN والمضيف. لذلك نستخدم
>    `0.0.0.0/1, 128.0.0.0/1, ::/1, 8000::/1`، والحارس يرفض `/0` حرفياً
>    (`TunnelConfigValidator`).
> 4. **لماذا Proton لا WARP:** Cloudflare WARP المجاني يستخدم GeoExit ليعيد عنوان خروج
>    مسجلاً قرب موقع المستخدم الحقيقي؛ ظهر `loc=SA` مع `warp=on`، فلم يتغير انطباع
>    الموقع في Roblox. استُبدل بـProton VPN (WireGuard) بخادم أمريكي؛ الخروج US على
>    IPv4 وIPv6. هذا ليس ضماناً ضد تغيّر سياسات المزوّد.
> 5. **الحارس:** `RobloxVpnGuard` خدمة LocalSystem تملك دورة حياة قصيرة: تتحقق من
>    المالك/heartbeat، تبدأ النفق (Manual)، تتحقق من handshake وegress وسياسة البلد،
>    تطبّق WFP، وتنظّف عند أي فشل/إغلاق/انهيار/إقلاع. هي ليست VM؛ الحماية Network +
>    حساب + WFP، وحدود الملفات تبقى ACL.
> 6. **لا autostart:** النفق و`WireGuardManager` Manual؛ الحارس وحده Delayed-Auto
>    للاسترداد من حالة قديمة. `Set-KillSwitch.ps1 -Mode Arm` يرفض العملية.
> 7. **قيود موثقة:** ICMP غير منسوب للمستخدم في WFP؛ DNS عالمي أثناء الجلسة؛ إنترنت
>    المضيف يمر عبر VPN أثناء الجلسة بسبب المسارات العامة؛ لا انقطاع حقيقي لخادم VPN
>    مُختبر؛ لا إعادة تشغيل حقيقية بعد آخر نشر؛ مدير محلي موثوق.
> 8. **الصوت/المايك (2026-12-28):** RobloxEnv يستخدم افتراضي ويندوز. اختيار جهاز مختلف
>    عبر AudioDeviceCmdlets نجح لحظياً لكنه لم يثبت في جلسة دخول RobloxEnv التالية؛ لذلك
>    أُلغي ربط اختيار الصوت ببدء Roblox. تقطيع الصوت مع بعض إعدادات المايك الافتراضية ما
>    زال غير محسوم. راجع `docs/TESTING.md`.
>
> الاختبارات: `tests/Test-Isolation.ps1` و`tests/Test-FailClosed.ps1` (انظر `docs/TESTING.md`).
> التفاصيل في `README.md`، `docs/ARCHITECTURE.md`، `docs/SECURITY.md`.

## المتطلبات الحاكمة

- Roblox الرسمي (تسجيل دخول، تحديثات، لعب) على Windows 11.
- الإنترنت للبيئة **فقط** عبر VPN، وقفل يفشل مغلقاً ولا يعتمد على استمرار تطبيق المراقبة.
- متصفح داخلي يتعامل مع روابط HTTP/HTTPS من Roblox والبيئة، دون تغيير متصفح حساب المضيف.
- تطبيق واحد، بيانات دائمة، اختبارات حقيقية وتوثيق.

## الخيارات التي دُرست

### 1) Windows Sandbox
- حسب [توثيق Microsoft](https://learn.microsoft.com/en-us/windows/security/application-security/application-isolation/windows-sandbox/): بيئة سطح مكتب معزولة بالـ hypervisor، **مؤقتة**: "The sandbox is temporary; closing it deletes all software, files, and state. Each launch provides a fresh instance." وهو يدعم virtual GPU، والنفق/الشبكة مفعّل افتراضياً (يمكن تعطيله).
- المشكلة: عدم الاستمرارية يعني إعادة تثبيت Roblox/تسجيل الدخول/الإعدادات في كل مرة، وهذا يخالف شرط "بيانات دائمة" ويجعل التحديثات والاستخدام اليومي غير عملي. كما أن Hypervisor detection من anti-cheat يبقى احتمالاً. لم نبنِ الحل عليه.
- يحتاج أيضاً تفعيل ميزة Windows وrestart.

### 2) Hyper-V / VM كاملة مع GPU
- عزل أقوى للملفات والشبكة، لكن Roblox لا يقدّم دعماً رسمياً موثقاً للتشغيل داخل Hyper-V/VM مع GPU-PV؛ تقارير المجتمع مختلطة.
- [نقاش DevForum حديث (آخر رد قبل 4 أيام) عن تشغيل Roblox على VM](https://devforum.roblox.com/t/how-can-i-run-roblox-on-a-vm/2813168): مشاركون يذكرون أن Hyper-V يحتاج nested virtualization وGPU passthrough، وأن "VM hardening" يعني الدخول في صراع مع Hyperion. هذا ليس ضماناً رسمياً ولا يثبت أنه مستحيل، لكنه خطر توافق حقيقي.
- GPU passthrough على منصة سطح مكتب واحدة معقد، والـ VMP/Hyper-V التي فعّلناها للبحث لم تُستكمل، ثم أُزيلت (restart واحد متبقٍ).
- لم نُكمل VM لأن الهدف الأول كان قفل الشبكة والمتصفح الداخلي على عميل Roblox الرسمي بأقل تغيير. 

### 3) App Sandbox / HCS / GPU-PV
- [App Sandbox](https://github.com/jamesstringer90/AppSandbox) مشروع مفتوح المصدر (MIT) يبني بيئة تطبيقات معزولة عبر HCS/containers وGPU-PV.
- يحتاج `VirtualMachinePlatform` وrestart، وكان على ما يبدو مساراً بحثياً غير مكتمل. أيضاً VM/container detection قد يؤثر على anti-cheat.
- استُخدم كمصدر إلهام، لكن لم يُعتمد.

### 4) VirtualBox / VMware
- عزل جيد، لكن GPU/الأداء/anti-cheat غير مضمونة، ويمثل طبقة إضافية ثقيلة على الجهاز. لم يُعتمد.

### 5) الحساب القياسي + جدار الحماية/WFP (المختار)
- سريع، أصلي (native GPU)، لا يحتاج restart، ويسمح للـ Roblox الرسمي بالتشغيل مباشرة.
- قفل الشبكة يُنفَّذ في Windows Firewall/WFP، وليس داخل التطبيق، فيصمد أمام موت المشغّل وانقطاع VPN.
- متصفح افتراضي مستقل للحساب عبر HKCU لا يؤثر على متصفح المضيف.
- العيب: ليس عزل VM؛ الملفات على `D:` أو المسارات العامة قد تكون متاحة. عولجت الشبكة بقوة، وعُزل ما يمكن من ملفات الحساب/الأسرار.

## قفل VPN: لماذا Windows Firewall/WFP؟

- WireGuard's own "kill switch" بمعناه العام يعتمد على قواعد WFP الديناميكية التي يضيفها العميل أثناء الاتصال؛ عند توقف الخدمة/العملية قد تُزال، والاعتماد عليها وحدها قد يفتح مساراً مباشراً. (هذا سبب شائع لعدم اعتبارها fail-closed.)
- الحل هنا: ملفات تعريف جدار الحماية تجعل الخروج Block بشكل دائم، مع قواعد سماح ضيقة تخص النفق/خدمة WireGuard/DNS. حتى لو لم يعمل المشغّل أو مات WireGuard service، تبقى Block.
- DNS: قاعدة Windows `CoreNet-DNS-Out-UDP` العريضة كانت ستسمح بتسريب DNS، فعُطّلت وتُفحص. السماح البديل: DNS من `svchost.exe` عبر واجهة النفق فقط.
- IPv6: لا سماح عام. يمر داخل النفق عند عمله فقط.

### دروس الاختبار
- **Endpoint IP حرفي:** عند القفل، DNS محجوب؛ WireGuard الذي يحتاج حل اسم خادمه بعد restart قد يفشل. الحل: IP حرفي في الإعداد.
- **GUID الواجهة:** عند توقف Wintun، يعرض `Get-NetFirewallInterfaceFilter` GUID ثابتاً بدل الاسم، فكان Status يعتبر القفل غير مسلَّح خطأً أثناء انقطاع VPN. أُصلح بمقارنة GUID المخزَّن بعد تطبيع الأقواس.
- **UCPD:** لا يمكن ضبط المتصفح الافتراضي لـ http/https برمجياً. اختُبرت طرق Registry/COM/offline hive/PS-SFTA؛ Windows يرفضها/يصححها. المسار الرسمي هو Settings UI. المصدر الرسمي: [Windows app defaults platform](https://learn.microsoft.com/en-us/windows/apps/develop/windows-integration/default-apps-platform).
- **المثبّت الرسمي:** المثبّت الصغير 8MB فشل بـ 403 على حزم الإصدار (حتى بدون VPN)، بينما `RobloxPlayerInstaller.exe` من download/client نجح. يجب توثيق ذلك لأي إعادة تثبيت.
- **زمن بدء التطبيق:** تسليح القفل وVPN قد يأخذ ~10–20 ثانية؛ لهذا الواجهة غير متزامنة وتمنع الأزرار أثناء العمل.

## عملية المتصفح الافتراضي

- [الرابط الرسمي](https://learn.microsoft.com/en-us/windows/apps/develop/windows-integration/default-apps-platform) ينص على أن Windows لا يسمح بتغيير التطبيقات الافتراضية برمجياً دون تفاعل المستخدم، وأن UCPD.sys يحمي بيانات الإعدادات. 
- لذلك: `Register-EnvironmentBrowser.ps1` يسجّل ProgId وCapabilities وOpenWithProgids فقط، والمستخدم يختار المتصفح من Settings مرة واحدة. لا توجد محاولة لتحاوز الحماية.
- RDP/تسجيل الدخول إلى الحساب لتهيئة Settings كان يدوياً؛ أُزيل RDP بعد ذلك. لم تكن هناك حاجة إلى RDP في الحل.

## Cloudflare WARP عبر WireGuard

- استُخدم WireGuard الرسمي (MIT) مع [wgcf](https://github.com/ViRb3/wgcf) (MIT) لتوليد ملف WARP، ثم خدمة WireGuard بالاسم `RobloxVPN`.
- تم التحقق العملي من `warp=on` عبر IPv4 و IPv6.
- لماذا ليس عميل WARP الرسمي؟ لأن التصميم يحتاج نفق WireGuard صريحاً يمكن التحكم به خدمةً وجداراً نارياً، وليس واجهة GUI؛ جرى تثبيت عميل WARP الرسمي أثناء البحث ثم أُزيل.
- الحدود: WARP مجاني، قد يتبدل عنوانه، قد تحجبه بعض الخدمات أو يكون له سياسات. ليس VPN خاصاً/مضمون السرية؛ مناسب لهدف "الإنترنت لا يخرج إلا عبر VPN" مع هذا المزوّد.

## المتصفح الداخلي

- WebView2 (Edge Chromium) X64: يمنح متصفحاً حديثاً دون كتابة محرك. NuGet: `Microsoft.Web.WebView2` 1.0.4443.33.
- WinForms للسرعة والتوافق مع Windows 11.
- قيود الأنظمة: http/https فقط؛ `roblox://` يُمرَّر للتطبيق الرسمي؛ others rejected.
- لا نغيّر متصفح المضيف. لا نستخدم سياسات جهاز تتجاوز UCPD.

## ما جُرّب وأُلغي

- تفعيل `VirtualMachinePlatform` وHyper-V للبحث. لم يُستخدم VM. جرت إزالتهما؛ `VirtualMachinePlatform` = `DisablePending` بعد آخر محاولة. يلزم restart واحد لإنهاء الإزالة. Hyper-V المتبقي `Disabled`.
- RDP/Bypass login for setup: أُزيلت العضوية؛ RDP غير مطلوب.
- WARP client GUI: أُزيل.
- App Sandbox/PS-SFTA/WARP vendor files: أُزيلت من المشروع.
- إخفاء `RobloxEnv` عن شاشة الدخول عبر `SpecialAccounts\UserList`: لم يُطبَّق؛ السبب الحقيقي لعدم ظهوره كان عدم إضافته إلى Users.
- محاولة نشر ACL لمنع حساب البيئة من `D:`: أُلغيت أثناء الانتشار البطيء ولم تُطبَّق؛ `D:` ما زال متاحاً. وثّقنا القيد.

## مصادر

- [Windows Sandbox — Microsoft Learn](https://learn.microsoft.com/en-us/windows/security/application-security/application-isolation/windows-sandbox/) (آخر تحديث 2026-03-29): بيئة disposable، VM معزولة، دعم virtual GPU، الشبكة مفعّلة افتراضياً.
- [Windows app defaults platform — Microsoft Learn](https://learn.microsoft.com/en-us/windows/apps/develop/windows-integration/default-apps-platform) (آخر تحديث 2026-09-26): حماية UCPD ومنع التغيير البرمجي.
- [WireGuard for Windows](https://git.zx2c4.com/wireguard-windows/about/): العميل الرسمي، MIT.
- [wgcf (ViRb3)](https://github.com/ViRb3/wgcf): MIT.
- [How can I run ROBLOX on a VM — DevForum](https://devforum.roblox.com/t/how-can-i-run-roblox-on-a-vm/2813168): نقاش حديث (آخر رد قبل 4 أيام من 2026-12-27) عن تعقيد تشغيل Roblox في VM/Hyper-V/GPU-PV وHyperion. مجتمعي وليس بياناً رسمياً.
- [App Sandbox](https://github.com/jamesstringer90/AppSandbox): مرجع للـ HCS/GPU-PV (MIT)، لم يُستخدم في الحل النهائي.

ملاحظة منهجية: توثيق Roblox الرسمي لا يقدّم دعم Hyper-V/Windows Sandbox كبيئة لعب معتمدة، وتقارير المجتمع قد تتغير مع تحديثات Hyperion. أي قرار VM مستقبلاً يحتاج اختباراً فعلياً على النسخة الحالية قبل الاعتماد عليه.
