# تداخل پلن اجرایی حسین با کار دسترسی (مهدی)

مبنا: «پلن اجرایی حسین و نیما» (H0 تا H6 و N2 تا N8)، برنچ تحویل `Pm-Comp-1405-09-09`.
کار دسترسی: شاخه‌ی `Mahdi-permissions-fixes-1405-09-11` (بک‌اند و فرانت)، سند کامل `docs/ProjectRoles-Permissions-Design.md`.
وضعیت بررسی: در `origin/Pm-Comp-1405-09-09` از ۲ دسامبر تا الان کامیت تازه‌ای نیست و شاخه‌ی مهدی دقیقاً روی نوک آن ساخته شده است (ادغام آزمایشی بدون کانفلیکت). یعنی اگر کار حسین هنوز محلی است، کانفلیکت‌ها وقتی پیدا می‌شوند که او pull یا push کند.

قاعده: «چه کسی در یک پروژه چه کاری می‌تواند بکند» (نقش‌های پروژه، مالکیت، مجوزهای پروژه‌ای، seed آن‌ها) با مهدی است. کارکرد (تأیید، قفل، فوتر، زمان‌بندی) با حسین.

## ۱. تداخل‌ها، به ترتیب شدت

| # | مرحله‌ی پلن | چه تداخلی | چه شود |
|---|---|---|---|
| ۱ | **H1:** شکستن `ProjectTabs.tsx` به `components/project-tabs/<Tab>.tsx`، انتقال دکمه‌ها از هدر به فوتر، `ElementActionBar` | مهدی در `ProjectTabs.tsx`، `ProjectContractInvoicesTabs.tsx` و `pages/ProjectPages.tsx` دکمه‌های افزودن، ویرایش، حذف و ارسال را با دسترسی پنهان کرده: propهای `canEdit`، `canDelete`، `canSubmit`، `canManageAddenda` و توابع `mayIn`/`allowedIn`. دکمه‌های هدر و `onSubmit` هم گیت شده‌اند. این بزرگ‌ترین منبع کانفلیکت است | قبل از شکستن، شاخه‌ی مهدی گرفته شود (ترجیحاً در `Pm-Comp-1405-09-09` ادغام شده باشد). هر تب بعد از انتقال همان propها را بگیرد. `canSave` و `canSubmit` در `ElementActionBar` از همان `allowedIn`/`mayIn` تغذیه شوند، نه شرط جدید |
| ۲ | **H1:** `ensureDraftProject()` و باز کردن تب‌های پروژه‌ی جدید | با نقش‌های پروژه روشن، مالک و مدیر از فرم منشور می‌آیند. سازنده‌ی پروژه خودش مالک یا مدیر نمی‌شود. اگر او نه مالک باشد نه مدیر نه عضو، بعد از ذخیره‌ی پیش‌نویس منشور، ثبت ریسک یا تیم در پروژه‌ی خودش ۴۰۳ می‌گیرد | **تصمیم لازم (مهدی با کارفرما):** سازنده به‌طور خودکار مالک شود، یا فرم مالک/مدیر را اجباری کند. تا تصمیم، حسین فقط تست کند و گزارش بدهد |
| ۳ | **H2، H3، H4:** «اعمال مالکیت (ownership)» در Team، Waterfall، Agile | قبلاً انجام شده، به شکل یک خط `permissions.RequireAsync(PermissionScope.Project, ...)` در اول هر عملیات | **حذف از پلن**. مالکیت جداگانه ننویسد |
| ۴ | **H2، H3، H4:** ارسال تیم/زمان‌بندی/بک‌لاگ برای تأیید، «مجوز و seed» | مجوز تازه (مثلاً Submit تیم، زمان‌بندی، بک‌لاگ) باید پروژه‌ای تعریف شود. پیش‌فرض‌ها: مالک و مدیر همه را دارند، عضو فقط `*.View` | تعریف مجوز با حسین، ولی `PermissionScope.Project`، دادن به نقش‌ها و seed مال مهدی. **به `Project Manager` و `Project Team` در `appsettings.json` مجوز اضافه نکند.** هر مسیر تازه یک خط بررسی دسترسی بخواهد و در `ProjectScopedModules.RouteSets` (تست‌های `ProjectScopedSafetyNetTests`) ثبت شود، وگرنه تست شکست می‌خورد |
| ۵ | **H3، H4:** «قفل ساختار تا تصمیم، بدون قفل گزارش پیشرفت اعضای تیم»، «مسئول فعالیت یا تسک فقط از تیم انتخاب شود» | مسئول، نقش ویژه‌ی هر فعالیت است. گزارش پیشرفت (`WaterfallProgress.Submit`) و وضعیت (`AgileStatus.Submit`) را فقط مسئولِ همان مورد می‌فرستد. سرور مسئول را فقط از مالک، مدیر و عضو تیم می‌پذیرد (غیر آن ۴۰۰) | قفل نباید مسیر گزارش مسئول را ببندد. فهرست انتخاب مسئول در UI باید همان سه گروه را نشان دهد (فقط تیم، مدیر و مالک غیر عضو را از دست می‌دهد) |
| ۶ | **H5:** «ownership» برای اقدامات | مجوزهای اقدام طبق تصمیم قبلی سراسری ماندند و نقش پروژه روی آن‌ها اعمال نشده | **انجام نشود تا با مهدی هماهنگ شود.** `approval.pending_edit` و قفل بدون مشکل است |
| ۷ | **H0:** اصلاح نگاشت تب‌ها در `ProjectSettingsTab` | مهدی همان فایل را عوض کرده (بخش وزن‌دهی غیرفعال برای فقط‌خواندنی، و `ProjectAccessPanel` در انتهای فایل) | کانفلیکت متنی کوچک. تغییر او فقط نگاشت باشد و آن دو بخش دست‌نخورده بماند |
| ۸ | **H3:** انتقال `ScheduleWeightsSubmissionCheck` از ارسال منشور به ارسال زمان‌بندی | `ProjectService` (Core) ارسال منشور را با `Projects.Submit` پروژه‌ای تصمیم می‌گیرد | تداخل منطقی ندارد. فقط در `ProjectService.cs` کار می‌کند، با نسخه‌ی مهدی ادغام شود |

## ۲. فایل‌هایی که مهدی عوض کرده و حسین نباید دوباره بنویسد

`NexusCore.Application/Identity/Permissions/*`؛ `Nexus.ProjectManagement.Core/Application/ProjectService.cs`، `ProjectVisibilityCheck.cs`، `Permissions/ProjectPermissions.cs` (ویرایش، ارسال و بایگانی پروژه‌ای، و باز کردن پروژه با قاعده‌ی دیدن سبد)؛ سرویس‌ها و endpointهای `Waterfall*`، `Agile*`، `Team*`، `Progress*` (خط بررسی دسترسی، `ScopedItem`، `ApplyVerifiedStatusAsync`، `WaterfallProgress.Confirm`)؛ `Nexus.Integrations.ProjectGovernance/Endpoints/ProjectGovernanceEndpoints.cs`؛ فرانت: `pages/ProjectPages.tsx`، `components/ProjectTabs.tsx`، `ProjectContractInvoicesTabs.tsx`، `ProjectSettingsTab(s).tsx`، `components/projectAccess/*`. در کانفلیکت، تکه‌ی دسترسی نسخه‌ی مهدی است و بقیه‌ی تغییر حسین می‌ماند.

## ۳. ترتیب پیشنهادی

۱. شاخه‌ی مهدی (که روی نوک `Pm-Comp-1405-09-09` است و ویژگی پیش‌فرض خاموش دارد) در `Pm-Comp-1405-09-09` ادغام شود. با `git pull --rebase` روزانه‌ای که پلن گفته، کار حسین روی آن سوار می‌شود.
۲. بعد از آن H1 (شکستن تب‌ها) انجام شود، نه قبل از آن.
۳. هر عملیات جدید بک‌اندی خط بررسی دسترسی بگیرد (بند ۱ ردیف ۴).

## پرامپت برای Claude حسین

```text
کار من (پلن اجرایی حسین، H0 تا H6) باید با کار دسترسی مهدی (شاخه‌ی Mahdi-permissions-fixes-1405-09-11 در هر دو ریپو) هماهنگ شود. برنچ تحویل ما Pm-Comp-1405-09-09 است.

۱. شاخه‌ی Mahdi-permissions-fixes-1405-09-11 را از هر دو ریپو fetch کن و docs/pm-completion/ACCESS-for-hossein.md را بخوان (و در صورت نیاز docs/ProjectRoles-Permissions-Design.md).
۲. قبل از کدنویسی بیشتر، تفاوت کارم با Pm-Comp-1405-09-09 را با شاخه‌ی مهدی مقایسه کن (git merge-tree یا یک merge آزمایشی در یک شاخه‌ی موقت) و فهرست فایل‌های کانفلیکت را بده.
۳. طبق فایل بالا:
   - H2/H3/H4: هر «اعمال مالکیت» که نوشته‌ام یا می‌خواهم بنویسم را حذف کن (در Team، Waterfall، Agile از قبل با یک خط permissions.RequireAsync(PermissionScope.Project, ...) انجام شده). هر مجوز تازه (ارسال تیم، زمان‌بندی، بک‌لاگ) را با PermissionScope.Project تعریف کن، و به نقش‌های Project Manager و Project Team در appsettings.json هیچ مجوزی اضافه نکن. هر مسیر تازه یک خط بررسی دسترسی داشته باشد و در ProjectScopedModules.RouteSets ثبت شود.
   - H5: مالکیت اقدامات را انجام نده؛ بنویس «نیاز به تصمیم مهدی». قفل approval.pending_edit را طبق پلن بساز.
   - H1: ProjectTabs.tsx را فقط بعد از ادغام شاخه‌ی مهدی بشکن. هر تب باید propهای canEdit، canDelete، canSubmit و canManageAddenda را نگه دارد، و canSave/canSubmit در ElementActionBar باید از allowedIn/mayIn صفحه‌ی پروژه بیاید، نه شرط تازه.
   - H3/H4: قفل ساختار نباید مسیر گزارش پیشرفت مسئول (ScopedItem) را ببندد. فهرست انتخاب مسئول در UI باید مالک، مدیر و اعضای تیم را نشان دهد.
   - H0: در ProjectSettingsTab فقط نگاشت تب‌ها را عوض کن و بخش‌های وزن‌دهی و ProjectAccessPanel را دست نزن.
۴. هیچ‌چیز را push نکن. در پایان گزارش بده: کانفلیکت‌ها، تغییراتی که در پلن یا کدم دادم، و آنچه نیاز به تصمیم مهدی دارد (به‌ویژه: سازنده‌ی پروژه با نقش‌های پروژه روشن مالک نمی‌شود و بعد از ذخیره‌ی پیش‌نویس منشور ممکن است ۴۰۳ بگیرد).
```
