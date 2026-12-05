# بخش‌هایی که در پلن حسین هست ولی کار مهدی است (حسین نباید انجام دهد)

وضعیت: حسین هنوز کارش را شروع نکرده، پس کافی است پلن خودش را اصلاح کند.
مرجع: شاخه‌ی `Mahdi-permissions-fixes-1405-09-11`، سند کامل `docs/ProjectRoles-Permissions-Design.md`، پلن‌ها روی شاخه‌ی `pm-completation-1405-09-09`.

قاعده‌ی کلی: «چه کسی در یک پروژه چه کاری می‌تواند بکند» (نقش‌های پروژه، مالکیت، ماتریس دسترسی، مجوزهای پروژه‌ای و seed آن‌ها) با مهدی است. حسین فقط کارکرد ماژول‌هایش را می‌سازد.

## ۱. موارد پلن حسین که باید حذف یا عوض شوند

| کجای پلن | چه نوشته | چه شود | چرا |
|---|---|---|---|
| مرحله ۲، ردیف ۶ | «اعمال مجوز مالکیت در ماژول‌های خودتان، بعد از اینکه نیما interface را push کرد» | **حذف** | برای Waterfall، Agile، Team و Progress روی شاخه‌ی مهدی انجام شده (یک خط `permissions.RequireAsync(PermissionScope.Project, ...)` در اول هر عملیات سرویس) |
| بخش «وابستگی به نیما»، بند «interface مجوز مالکیت» | منتظر interface از نیما | **حذف** | interface وجود دارد (`IProjectOwnershipAuthorizer`) و مرز تازه‌ی نقش‌های پروژه در `NexusCore.Application/Identity/Permissions` ساخته شده (`IScopedPermissionAuthorizer`) |
| README، چک‌لیست بند ۵ (برای ماژول‌های او) | «مجوز در `Permissions/*` تعریف و به نقش‌های Project Manager / Project Team در `appsettings.json` داده شود» | **تعریف مجوز جدید با خودش، ولی دادنش به این دو نقش و seed و اینکه پروژه‌ای باشد یا سراسری، حذف** | با مهدی مشترک است. به `Project Manager` و `Project Team` در `appsettings.json` مجوز جدید اضافه نکند (قاطی شدن نقش سازمانی و نقش پروژه) |
| README، چک‌لیست بند ۸ | «چه کسی می‌تواند ویرایش کند (مدیر / مالک / عضو / ادمین)» | **حذف از چک‌لیست او** | همان ماتریس نقش‌های پروژه است (مهدی) |
| اقدامات (`Nexus.Actions*`) | هر «مالکیت» برای اقدامات | **انجام نشود، ابتدا با مهدی هماهنگ شود** | مجوزهای اقدام طبق تصمیم قبلی سراسری ماندند و نقش پروژه روی آن‌ها اعمال نشده. مالکیت اقدام (مالک خودِ اقدام) چیز دیگری است و با مهدی روشن می‌شود |

## ۲. فایل‌هایی که مهدی دست زده و حسین نباید دوباره بنویسد

| فایل | تغییر مهدی |
|---|---|
| `Nexus.ProjectManagement.Core/Application/ProjectService.cs`، `Permissions/ProjectPermissions.cs` | ویرایش، ارسال و بایگانی پروژه با نقش پروژه تصمیم‌گیری می‌شود؛ `GET /projects/{id}` از قاعده‌ی دیدن سبد پروژه‌ها پیروی می‌کند (`ProjectVisibilityCheck`). فقط وقتی `Features:ProjectAccess:Enabled` روشن است |
| `Nexus.ProjectManagement.Waterfall*`، `Agile*`، `Team*`، `Progress*` | یک خط بررسی دسترسی در اول هر عملیات سرویس، `ScopedItem` برای مسئول، `ApplyVerifiedStatusAsync` در Agile، `WaterfallProgress.Confirm` |
| `NexusCore.Application/Identity/Permissions/*` | `PermissionScope`، `IScopedPermissionAuthorizer`، `ScopedItem`، `IItemResponsibleValidator` |
| `Nexus.Integrations.ProjectGovernance/Endpoints/ProjectGovernanceEndpoints.cs` | ذخیره‌ی تنظیمات پروژه، دسترسی ویرایش را در همان پروژه می‌سنجد |

حسین مالک Core است. اگر در `ProjectService.cs` یا `ProjectPermissions.cs` کاری دارد، قبل از شروع با مهدی هماهنگ کند. در مرج، نسخه‌ی دسترسی (مهدی) در این دو فایل نگه داشته می‌شود و بقیه‌ی تغییرات حسین سر جایش می‌ماند.

## ۳. مهم: «گام صفر» (شکستن `ProjectTabs.tsx`) با کار مهدی درگیر است

مهدی در `components/ProjectTabs.tsx`، `ProjectContractInvoicesTabs.tsx` و `pages/ProjectPages.tsx` دکمه‌های ثبت، ویرایش، حذف و ارسال را بر اساس دسترسی پروژه‌ای پنهان کرده است (propهای `canEdit`، `canDelete`، `canSubmit`، `canManageAddenda` و تابع‌های `mayIn` و `allowedIn`). اگر حسین فایل را قبل از ادغام بشکند، همه‌ی این تغییرها کانفلیکت می‌شود.

دو راه امن، بر ترتیب اولویت:
1. گام صفر را **بعد از** ادغام شاخه‌ی مهدی در شاخه‌ی مشترک انجام دهد.
2. اگر مجبور است زودتر بشکند، هر تب بعد از انتقال دقیقاً همان propها را بگیرد و در `ProjectPages.tsx` همان‌طور که هست بماند. یعنی «بدون تغییر رفتار» شامل این propها هم باشد.

## ۴. مواردی که با حسین می‌ماند ولی باید بداند (هماهنگی، نه حذف)

- اثر حذف عضو تیم روی مسئول فعالیت یا تسک (در پلن او هست): مسئول باید عضو تیم پروژه باشد. ثبت مسئول بیرونی ۴۰۰ می‌دهد و مسئولی که از تیم رفته حق گزارش ندارد. در تصمیمش همین را در نظر بگیرد.
- نحوه‌ی ذخیره‌ی عضویت تیم، منبع نقش «عضو تیم» است (`IProjectMembershipReader`). هر تغییرش را به مهدی خبر بدهد.
- هر عملیات تازه در سرویس‌هایش یک خط بررسی دسترسی بخواهد. تست‌های `WaterfallHttpTests`، `AgileHttpTests` و `ProjectScopedSafetyNetTests` اگر جا بیفتد شکست می‌خورند. با مهدی هماهنگ کند یا همان یک خط را بگذارد.
- فهرست دکمه‌های داخل جزئیات Waterfall و Agile که هنوز بر اساس دسترسی پنهان نمی‌شوند، با مهدی است.

## ۵. بقیه‌ی پلن حسین بدون تغییر می‌ماند

زمان‌بندی، چابک، تیم، اقدامات، گزارش پیشرفت، MS Project، منحنی S، وزن‌دهی، اسپرینت، تأییدکننده‌های ۲ و ۳، `GovernanceRole`، گام صفر (با شرط بند ۳) و endpointهای کارتابل و سبد پروژه‌ها.

## پرامپت برای Claude حسین

```text
پلن من (docs/pm-completion/PLAN-hossein.md) را قبل از شروع کار اصلاح کن، بدون اینکه کدی بنویسی.

۱. از ریپوی nexuscore-taskmanagement شاخه‌ی Mahdi-permissions-fixes-1405-09-11 را fetch کن و فایل docs/pm-completion/ACCESS-for-hossein.md را بخوان (و در صورت نیاز docs/ProjectRoles-Permissions-Design.md).
۲. در PLAN-hossein.md فقط بخش‌های جدول «۱. موارد پلن حسین که باید حذف یا عوض شوند» را اصلاح کن:
   - مرحله ۲ ردیف ۶ (اعمال مجوز مالکیت در ماژول‌های خودم) را حذف کن.
   - بند «interface مجوز مالکیت» را از «وابستگی به نیما» حذف کن.
   - هرجا نوشته مجوز جدید به نقش‌های Project Manager / Project Team داده شود، یا «چه کسی می‌تواند ویرایش کند»، آن را از وظیفه‌ی من خارج کن و بنویس «با مهدی».
   - برای Actions: مالکیت را از پلن بردار و یک ردیف «نیاز به تصمیم با مهدی» بگذار.
۳. یک بخش کوتاه «مرز با کار دسترسی (مهدی)» در همان پلن اضافه کن که همین قاعده را بنویسد: چه چیزی با مهدی است و کدام فایل‌ها را بازنویسی نکنم (Core: ProjectService.cs و ProjectPermissions.cs، مرز دسترسی در NexusCore.Application/Identity/Permissions، یک خط بررسی دسترسی در سرویس‌های Waterfall/Agile/Team/Progress).
۴. «گام صفر» (شکستن ProjectTabs.tsx) را طوری بازنویسی کن که یا بعد از ادغام شاخه‌ی مهدی انجام شود، یا هر تب همان propهای canEdit/canDelete/canSubmit/canManageAddenda را حفظ کند (بند ۳ فایل).
۵. بقیه‌ی پلن را دست نزن. در پایان فقط فهرست خط‌هایی را که عوض کردی (قبل و بعد) به من نشان بده و هیچ کدی را تغییر نده یا commit نکن مگر خودم بگویم.
```
