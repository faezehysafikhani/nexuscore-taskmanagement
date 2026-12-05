# بخش‌هایی که در پلن نیما بود ولی کار مهدی است (نیما نباید انجام می‌داد)

وضعیت: نیما پلنش را انجام داده است. هر چه از موارد زیر را ساخته، یا باید قبل از ادغام برگردد، یا هنگام ادغام نسخه‌ی مهدی اصلی حساب شود.
مرجع: شاخه‌ی `Mahdi-permissions-fixes-1405-09-11`، سند کامل `docs/ProjectRoles-Permissions-Design.md`، پلن‌ها روی شاخه‌ی `pm-completation-1405-09-09`.

قاعده‌ی کلی: «چه کسی در یک پروژه چه کاری می‌تواند بکند» (نقش‌های پروژه، مالکیت، ماتریس دسترسی قرارداد، مجوزهای پروژه‌ای و seed آن‌ها) با مهدی است. کارکرد ماژول‌های نیما (چرخه‌ی پیش‌نویس و تأیید، نسخه‌ی سند، دلیل تأخیر، محاسبات قرارداد) با خودش است و دست نمی‌خورد.

## ۱. موارد پلن نیما که کار مهدی است

| کجای پلن | چه نوشته | وضعیت درست |
|---|---|---|
| «کار بین‌بخشی: مجوز بر اساس مالکیت» و مرحله ۲ ردیف ۱ | طراحی interface و option مالکیت (خاموش به‌صورت پیش‌فرض) | مال مهدی. interface از قبل هست (`IProjectOwnershipAuthorizer`) و مرز نقش‌های پروژه روی آن ساخته شده |
| مرحله ۲ ردیف ۷ | اعمال مالکیت در ماژول‌های خودش (ریسک، ذی‌نفع، دلیل تأخیر، سند، قرارداد) | مال مهدی. روی شاخه‌ی مهدی همه با یک خط `permissions.RequireAsync(PermissionScope.Project, ...)` انجام شده |
| قرارداد: «ماتریس دسترسی قرارداد و صورت‌حساب اعمال شود» و مرحله ۲ ردیف ۲ (قسمت ماتریس) | اعمال ماتریس جدا (پشت option) | مال مهدی. ماتریس قدیمی در نقش‌های پروژه ادغام شد (`ContractAccessGuard` دو حالت دارد، `ContractInvoices.View` دیدن قرارداد را از دیدن صورت‌حساب جدا می‌کند). بقیه‌ی قرارداد (جمع‌ها، سقف پیشرفت، تأیید) مال نیماست |
| README، چک‌لیست بند ۵ | دادن مجوزها به نقش‌های Project Manager / Project Team در `appsettings.json` | مال مهدی. به این دو نقش مجوز جدید اضافه نشود |
| README، چک‌لیست بند ۸ | چه کسی می‌تواند ویرایش کند (مدیر / مالک / عضو / ادمین) | مال مهدی، همان ماتریس نقش‌های پروژه |

## ۲. اگر نیما این‌ها را ساخته بود: کدام‌ها بیفتند، کدام بماند

**قاعده‌ی تصمیم برای هر تکه (hunk):**
- اگر درباره‌ی *چه کسی اجازه دارد* است (بررسی دسترسی، مالکیت، مدیر/مالک، ماتریس، تعریف دامنه‌ی مجوز، seed نقش‌ها) ← **نسخه‌ی مهدی اصلی است**؛ تکه‌ی نیما حذف یا برگردانده شود.
- اگر درباره‌ی *کارکرد ماژول* است (فیلد، اعتبارسنجی، چرخه‌ی تأیید، پیش‌نویس، محاسبه، schema، UI فرم) ← **نسخه‌ی نیما می‌ماند**، حتی در همان فایل.
- اگر یک فایل هر دو را دارد ← فقط تکه‌ی دسترسی عوض شود.

**فایل‌هایی که در کانفلیکت نسخه‌ی مهدی اصلی است (فقط تکه‌ی دسترسی‌شان):**

| فایل یا مسیر | نسخه‌ی مهدی |
|---|---|
| `Nexus.ProjectManagement.Risk/Application/RiskService.cs` و `Stakeholder`، `Documents`، `Progress` (فایل‌های `DelayReason*`)، `Deliverables`، `Kpi` (سرویس‌ها و endpointها) | یک خط `permissions.RequireAsync(PermissionScope.Project, projectId, X, ct)` در اول هر عملیات؛ مسیرهای تأییدشده (`ApplyVerified...`) بدون بررسی؛ در Documents یک نشتی بین سازمان‌ها بسته شد (`FindAsync`) |
| `Nexus.ProjectManagement.Contracts/Application/ContractAccess.cs`، `ContractAddendumService.cs`، `ContractInvoiceService.cs`، `ContractService.cs` | `ContractAccessGuard` و پاس دادن دسترسی مورد نیاز به هر بررسی |
| `Nexus.ProjectManagement.Contracts/Permissions/ContractPermissions.cs` | همه‌ی ۹ دسترسی پروژه‌ای‌اند، به‌علاوه‌ی `ContractInvoices.View` |
| `Nexus.Integrations.ProjectGovernance/Application/GovernanceContractAccessPolicy.cs` و `Endpoints/ProjectGovernanceEndpoints.cs` | سیاست قدیمی ماتریس فقط وقتی کار می‌کند که ویژگی خاموش باشد؛ ذخیره‌ی تنظیمات پروژه دسترسی ویرایش را در همان پروژه می‌سنجد |
| `PM-PostBank-Api/appsettings.json` | فقط `Features:ProjectAccess:Enabled=false`؛ نقش‌های Project Manager و Project Team **دسترسی جدید نمی‌گیرند** |
| `NexusCore.Application/Identity/Permissions/*`، `Nexus.ProjectManagement.Core/Application/ProjectService.cs`، `Permissions/ProjectPermissions.cs` | مرز نقش‌های پروژه و دسترسی خود پروژه |
| فرانت: `components/ProjectTabs.tsx`، `ProjectContractInvoicesTabs.tsx`، `pages/ProjectPages.tsx`، `components/projectAccess/*`، `components/ProjectSettingsTab(s).tsx`، `directory/contractOps.ts` (فقط تکه‌ی «PUT قرارداد فقط وقتی فیلدها عوض شده») | propهای `canEdit`، `canDelete`، `canSubmit`، `canManageAddenda`، توابع `mayIn` و `allowedIn`، و `useProjectPermissions` |

**آنچه حتماً با نیما می‌ماند و نباید برگردد:** چرخه‌ی پیش‌نویس و ارسال، قفل «در انتظار تأیید»، `ActivityId` دلیل تأخیر و SQL آن، نسخه‌ی سند و دکمه‌ی «ثبت نسخه جدید»، `ContractCalculator` و سقف صورت‌حساب بر پیشرفت، توصیف‌گرهای موضوع تأیید، تست‌های چرخه (`RiskLifecycleTests` و غیره)، مالک ریسک سازگار با تیم، `ApplyVerifiedResponseStatusAsync`.

## ۳. چند خطر مشخص هنگام ادغام

- **دو interface مالکیت:** اگر نیما interface یا optionی جدا برای مالکیت ساخته (مثلاً `EnforceOwnership` تازه یا `CheckCanManage` عوض‌شده)، با مرز مهدی دوتایی می‌شود. نسخه‌ی مهدی می‌ماند و نسخه‌ی موازی حذف می‌شود.
- **ماتریس قرارداد:** اگر نیما `EnforceAccessMatrix` را در سرویس‌ها اعمال کرده، با `ContractAccessGuard` تداخل می‌کند. با ویژگی روشن، ماتریس قدیمی کنار می‌رود و نقش‌های پروژه جایش را می‌گیرند. با ویژگی خاموش رفتار قدیمی دست‌نخورده است.
- **seed نقش‌ها:** اگر دسترسی جدید به `Project Manager` یا `Project Team` در `appsettings.json` داده شده، حذف شود.
- **دامنه‌ی مجوز:** اگر مجوز جدیدی در `Permissions/*` ساخته، تعریفش می‌ماند ولی `PermissionScope.Project` و اینکه چه نقشی آن را دارد با مهدی است.
- **UI:** اگر نیما دکمه‌ها را با شرط خودش (`isPMOrOwnerOrAdmin` و مانند آن) پنهان کرده، در فایل‌های جدول بالا نسخه‌ی مهدی اصلی است.
- **تست:** بعد از ادغام، `ProjectScopedSafetyNetTests`، `ContractHttpTests`، `ProjectRolesHttpTests` و تست‌های چرخه‌ی خود نیما باید سبز بمانند (به‌جز ۳ شکست قدیمی شناخته‌شده).

## پرامپت برای Claude نیما

```text
کار من (شاخه‌ی کار نیما) باید با کار دسترسی مهدی ادغام شود. بخشی از چیزی که در پلنم بود (PLAN-nima.md) در واقع کار مهدی است و نباید توسط من انجام می‌شد.

۱. از ریپوی nexuscore-taskmanagement شاخه‌ی Mahdi-permissions-fixes-1405-09-11 را fetch کن و docs/pm-completion/ACCESS-for-nima.md را بخوان (و در صورت نیاز docs/ProjectRoles-Permissions-Design.md). همین کار را برای ریپوی فرانت POSTBANKPMUI با همان نام شاخه بکن.
۲. بدون تغییر دادن شاخه‌ی من، تفاوت کار من با نقطه‌ی مشترک (merge-base) را بررسی کن و هر تکه را در یکی از دو دسته بگذار:
   الف) «دسترسی»: بررسی اینکه چه کسی اجازه دارد (مالکیت، مدیر/مالک بودن، ماتریس دسترسی قرارداد، اعمال دسترسی در سرویس‌ها، دامنه‌ی مجوز، seed دسترسی به نقش‌های Project Manager/Project Team در appsettings.json، پنهان‌کردن دکمه‌ها با شرط دسترسی در UI).
   ب) «کارکرد ماژول»: چرخه‌ی پیش‌نویس و تأیید، فیلدها، اعتبارسنجی، نسخه‌ی سند، ActivityId دلیل تأخیر، محاسبات قرارداد، schema و SQL، فرم‌ها.
۳. یک شاخه‌ی ادغام از شاخه‌ی مهدی بساز و شاخه‌ی من را در آن merge کن. قاعده‌ی کانفلیکت: برای تکه‌های دسته‌ی الف نسخه‌ی مهدی را نگه دار؛ برای دسته‌ی ب نسخه‌ی من را نگه دار؛ اگر یک فایل هر دو را دارد فقط تکه‌ی دسترسی را از مهدی بردار. فایل‌هایی که باید اولویتشان با مهدی باشد در جدول بند ۲ فایل ACCESS-for-nima.md آمده.
۴. اگر چیزی از دسته‌ی الف بدون کانفلیکت وارد شده و با نسخه‌ی مهدی تکراری است (مثلاً interface یا option مالکیت دوم، یا اعمال ماتریس قرارداد جدا)، آن را حذف کن.
۵. هیچ چیز از دسته‌ی ب را برنگردان.
۶. بعد از ادغام بک‌اند را build کن و تست‌ها را اجرا کن (ProjectScopedSafetyNetTests، ContractHttpTests، ProjectRolesHttpTests و تست‌های چرخه‌ی خودم)؛ فرانت را با npx tsc --noEmit بسنج. فقط ۳ شکست قدیمی شناخته‌شده قابل قبول است.
۷. در پایان گزارش بده: فهرست تکه‌های دسته‌ی الف که حذف یا با نسخه‌ی مهدی جایگزین شدند (فایل و دلیل)، فهرست تکه‌های دسته‌ی ب که نگه داشتی، و نتیجه‌ی build و تست. چیزی را push نکن و روی شاخه‌ی مهدی یا شاخه‌ی من مستقیم تغییر نده؛ فقط روی شاخه‌ی ادغام کار کن.
```
