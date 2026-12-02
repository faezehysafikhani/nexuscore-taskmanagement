# طراحی نقش‌های پروژه و دسترسی‌های مخصوص هر پروژه

وضعیت: **پیش‌نویس طراحی، هنوز کدی نوشته نشده است.** شاخه‌ی کاری: `Mahdi-permissions-fixes-1405-09-11` (از `Pm-Comp-1405-09-09`).

## ۱. هدف

کارفرما می‌خواهد دو چیز را از هم جدا کند:

1. **دسترسی سازمانی:** آنچه یک سمت یا پست در سازمان می‌تواند بکند (همین الان با `PositionPermission` کار می‌کند).
2. **نقش در پروژه:** مالک، مدیر و عضو تیم پروژه. این نقش‌ها به جایگاه سازمانی ربطی ندارند (یک بار مدیرعامل مدیر پروژه است، بار دیگر یک کارشناس).

هر نقش پروژه یک **قالب پیش‌فرض** دارد و هر پروژه می‌تواند برای هر نقش **تفاوت اختصاصی** داشته باشد.

## ۲. تصمیم‌هایی که گرفته شده

| # | تصمیم |
|---|---|
| ۱ | دسترسی سازمانی فقط کارهای **سراسری** را کنترل می‌کند. دسترسی‌های داخل پروژه فقط از نقش پروژه می‌آیند. |
| ۲ | تفاوت اختصاصی پروژه **برنده است**. اگر در یک پروژه دسترسی از یک نقش برداشته شود، آن نقش آن را ندارد، حتی اگر قالب پیش‌فرض داده باشد. |
| ۳ | استثنای ادمین: کسی که `Projects.ManageAll` دارد از این محدودیت مستثناست. |
| ۴ | تفاوت اختصاصی فقط برای **نقش** است، نه برای یک فرد. |
| ۵ | نقش‌ها فعلاً ثابت‌اند (مالک، مدیر، عضو تیم). «مسئول» روی هر فعالیت است و در فاز بعدی می‌آید. |
| ۶ | `Actions.*` سراسری می‌ماند (ماژول مستقل از پروژه است). `Delegation.Manage` و `Alignment.View` هم سراسری‌اند. |

## ۳. وضع فعلی که طراحی روی آن سوار می‌شود

- `PermissionDefinition(Name, Module, Description)` در `NexusCore.Application/Identity/Permissions/IdentityPermissions.cs` تعریف شده و هر ماژول با `IPermissionCatalog` دسترسی‌هایش را ثبت می‌کند.
- اندپوینت‌ها با `RequireAuthorization(<Permission>)` محافظت می‌شوند. این سیاست فقط ادعای `permission` در توکن را نگاه می‌کند و **از پروژه خبر ندارد**.
- سرویس‌های Risk، Stakeholder، Documents، DelayReason و RiskResponseSubmission از قبل از `IProjectOwnershipAuthorizer` (در `Nexus.ProjectManagement.Core/Application/ProjectOwnership.cs`) استفاده می‌کنند، یعنی **یک seam پروژه‌ای در سطح سرویس از قبل وجود دارد.** این seam اختیاری است و با `ProjectOptions.EnforceOwnership` (پیش‌فرض خاموش) کنترل می‌شود.
- `ProjectService.CheckCanManage` همین قاعده (مدیر، مالک یا `ManageAll`) را جداگانه و دوباره پیاده کرده است.
- `ProjectMember` و `IProjectMembershipReader` عضویت تیم را می‌دهند. `ProjectMember.RoleTitle` فقط متن آزاد است.
- `GovernanceContractAccessPolicy` یک ماتریس دسترسی «نقش × قرارداد» برای هر پروژه دارد. این الگوی نزدیک به نیاز ماست و باید با سیستم جدید یکی شود.

## ۴. اصول معماری (چیزهایی که نباید شکسته شوند)

1. **TM و هاست‌های دیگر بدون تغییر کار کنند.** ماژول جدید اختیاری است و هر هاست خودش ثبت می‌کند. هاستی که ثبتش نکند همان رفتار فعلی را می‌بیند.
2. **NexusCore (هسته) هیچ ماژولی را نمی‌شناسد.** در هسته فقط یک مفهوم عمومی (`PermissionScope`) اضافه می‌شود، بدون هیچ اشاره‌ای به پروژه.
3. **هر چه مخصوص پروژه است در ماژول پروژه بماند.** قرارداد (interface) در `Nexus.ProjectManagement.Core` است و پیاده‌سازی و داده در ماژول جدید.
4. **قابلیت جدید پشت سوییچ با پیش‌فرض «بدون تغییر» بیاید**، مثل `EnforceOwnership`.
5. **سازگاری عقب‌رو:** ستون و مقدار جدید در هسته یا تغییر Migration مشترک نداریم. فیلد تازه روی `PermissionDefinition` پارامتر اختیاری با پیش‌فرض است تا همه‌ی `new(...)`های موجود بی‌تغییر بمانند.

## ۵. ساختار پیشنهادی

### ۵.۱ تغییر در هسته (کوچک و عمومی)

```csharp
public enum PermissionScope { Global = 0, Project = 1 }

public sealed record PermissionDefinition(
    string Name, string Module, string Description,
    PermissionScope Scope = PermissionScope.Global);
```

- پیش‌فرض `Global` است، پس هیچ کدی که الان وجود دارد تغییر نمی‌کند.
- **ستون جدید در جدول `Permissions` نمی‌گذاریم.** محدوده، فراداده‌ی کد است و موقع اجرا از کاتالوگ‌ها خوانده می‌شود. به این ترتیب Migration مشترک بین هاست‌ها لازم نیست.
- `PermissionDto` یک فیلد اختیاری `Scope` می‌گیرد تا UI بتواند دسترسی‌های `Project` را از دیالوگ سمت‌ها پنهان کند. در `GET /api/identity/permissions` پیش‌فرض `Global` است.

### ۵.۲ قرارداد در `Nexus.ProjectManagement.Core`

```csharp
public interface IProjectPermissionResolver
{
    Task<bool> HasAsync(Guid projectId, string permission, CancellationToken ct);
    Task<IReadOnlySet<string>> ListAsync(Guid projectId, CancellationToken ct);
}
```

- اختیاری، مثل `IProjectMembershipReader` و `IVisibilityRules`. ثبت‌نشده یعنی رفتار فعلی.
- `IProjectOwnershipAuthorizer` یک متد جدید `RequireAsync(projectId, permission)` می‌گیرد که به resolver تکیه می‌کند. متدهای قدیمی (`Manage/Contribute/Responsible`) برای ماژول‌هایی که هنوز مهاجرت نکرده‌اند می‌مانند. ماژول‌ها یکی‌یکی از آن‌ها به `RequireAsync` می‌روند.

### ۵.۳ ماژول جدید: `Nexus.Integrations.ProjectAccess` و `.Infrastructure`

مطابق الگوی `Nexus.Integrations.ProjectStrategyAlignment` (ماژول integration با لایه‌ی Infrastructure جدا و DbContext مخصوص خودش). schema دیتابیس: `project_access`.

وابستگی‌ها: `Core` (پروژه، مدیر، مالک)، `Team` (عضویت)، و `NexusCore.Application` (کاتالوگ دسترسی‌ها). هیچ ماژولی به آن وابسته نیست. فقط هاست آن را ثبت می‌کند.

### ۵.۴ جدول‌ها

**`ProjectRoleDefinition`** (نقش‌های هر مستأجر)

| ستون | توضیح |
|---|---|
| `Id` | |
| `TenantId` | |
| `Key` | `Owner` / `Manager` / `Member`. شناسه‌ی پایدار برای کد. |
| `Title` | عنوان نمایشی |
| `IsSystem` | نقش ثابت، قابل حذف نیست |
| `SortOrder` | |

یکتا: `(TenantId, Key)`.

**`ProjectRolePermission`** (قالب پیش‌فرض)

| ستون | توضیح |
|---|---|
| `RoleId` | |
| `PermissionName` | **با نام**، نه با شناسه. همان روش `PositionPermission`. ماژول جدول خودش را دارد و به جدول `Permissions` هسته FK ندارد. |

کلید: `(RoleId, PermissionName)`.

**`ProjectRoleOverride`** (تفاوت اختصاصی هر پروژه)

| ستون | توضیح |
|---|---|
| `Id`، `TenantId` | |
| `ProjectId` | فقط Guid، بدون FK به جدول ماژول Core |
| `RoleId` | |
| `PermissionName` | |
| `IsGranted` | `true` = این پروژه این دسترسی را اضافه می‌کند، `false` = برمی‌دارد |

یکتا: `(ProjectId, RoleId, PermissionName)`. **نبودن ردیف یعنی ارث‌بری از قالب.**

**چرا قالب «صریح و در جدول» است و در کد نیست؟** اگر پیش‌فرض‌ها فقط در کد باشند، با عوض شدن کد، رفتار همه‌ی سازمان‌ها بی‌صدا عوض می‌شود. ردیف‌های قالب موقع اولین خواندن برای هر مستأجر از `ProjectRoleDefaults` (ثابت کد) ساخته می‌شوند و از آن به بعد قالب مستأجر مستقل است.

### ۵.۵ الگوریتم تعیین دسترسی

```
HasAsync(user, projectId, permission):
  اگر دسترسی محدوده‌ی Global است       → همان بررسی ادعای توکن (بدون تغییر)
  اگر کاربر Projects.ManageAll دارد     → مجاز
  نقش‌های کاربر در این پروژه:
      Owner   اگر project.OwnerUserId   == user
      Manager اگر project.ManagerUserId == user
      Member  اگر عضو ProjectMember باشد
  برای هر نقش:
      سلول = override(پروژه، نقش، دسترسی)  اگر وجود داشته باشد
             وگرنه قالب(نقش) شامل دسترسی است؟
  مجاز اگر حداقل یک نقش «روشن» بود
```

**نکته‌ی قابل بحث:** اگر کسی دو نقش دارد (مثلاً مدیر و عضو) و برای مدیر Deny ثبت شده ولی عضو دسترسی دارد، نتیجه «مجاز» است (اجتماع). این ساده‌ترین قاعده است. اگر کارفرما بخواهد Deny بر همه‌ی نقش‌های همان فرد غلبه کند، باید قاعده‌ی دیگری انتخاب شود.

پیش‌نیازهای دسترسی (`PermissionPrerequisites`) همین‌جا هم اعمال می‌شوند (مثلاً ویرایش ریسک مستلزم مشاهده ریسک است).

### ۵.۶ نقطه‌ی اتصال به اندپوینت‌ها (**پرریسک‌ترین بخش طراحی**)

سیاست اندپوینت (`RequireAuthorization(RiskPermissions.Edit)`) فقط ادعای توکن را می‌بیند. دسترسی‌های محدوده‌ی `Project` دیگر به سمت‌ها داده نمی‌شوند، پس این سیاست بدون تغییر برای همه رد می‌کند.

راه پیشنهادی:
1. برای دسترسی‌های `Project` یک نیازمندی جدید `ProjectScopedPermissionRequirement` ثبت می‌شود. وقتی قابلیت روشن است، فقط «کاربر وارد شده» را می‌پذیرد و تصمیم دقیق را به سرویس می‌سپارد.
2. **تصمیم نهایی همیشه در سرویس** با `RequireAsync(projectId, permission)` گرفته می‌شود (آنجا `projectId` معلوم است). این مسیر باید **بسته‌شونده در خطا** باشد (اگر resolver هست و بررسی انجام نشد، رد).
3. وقتی قابلیت خاموش است، همان سیاست قدیمی (ادعای توکن) عمل می‌کند.

**خطر:** اگر سرویسی فراموش کند `RequireAsync` را صدا بزند، اندپوینتش برای هر کاربر واردشده باز می‌ماند. راه کاهش: یک تست ترکیبی در `Nexus.CompositionTests` که برای **هر دسترسی با محدوده‌ی Project** بررسی کند کاربر بدون نقش در پروژه ۴۰۳ می‌گیرد. هیچ ماژولی بدون این تست مهاجرت داده نمی‌شود.

### ۵.۷ سوییچ و ثبت

- گزینه‌ی `ProjectAccessOptions.Enabled` (پیش‌فرض `false`)، از بخش پیکربندی `Features:ProjectAccess`.
- خاموش: هیچ‌چیز تغییر نمی‌کند. اندپوینت‌ها با ادعای توکن کار می‌کنند و `IProjectPermissionResolver` ثبت نمی‌شود.
- روشن: دسترسی‌های `Project` فقط از resolver می‌آیند.

## ۶. API (ماژول جدید)

همه زیر `/api/project-management/access`، با دسترسی سراسری برای مدیریت.

| مسیر | کار |
|---|---|
| `GET /roles` | فهرست نقش‌ها و قالب هر کدام |
| `PUT /roles/{key}/permissions` | تغییر قالب پیش‌فرض یک نقش |
| `GET /projects/{projectId}` | ماتریس مؤثر پروژه (قالب + تفاوت‌ها + نقش هر فرد) |
| `PUT /projects/{projectId}/roles/{key}/overrides` | ثبت تفاوت اختصاصی (فهرست دسترسی‌های روشن و خاموش) |
| `DELETE /projects/{projectId}/roles/{key}/overrides` | بازگشت به پیش‌فرض |
| `GET /projects/{projectId}/me` | دسترسی‌های مؤثر کاربر جاری در این پروژه، برای UI |

دسترسی‌های جدید مدیریت: `ProjectAccess.ManageTemplates` (سراسری) و `ProjectAccess.ManageProject` (در سطح پروژه، پیش‌فرض مالک و مدیر).

## ۷. مهاجرت داده

سمت‌های فعلی دسترسی‌های داخل پروژه را در `PositionPermission` دارند. سه مرحله:

1. ماژول و جدول‌ها را اضافه می‌کنیم، **خاموش**. هیچ رفتاری عوض نمی‌شود.
2. اسکریپت مهاجرت: برای هر مستأجر، قالب نقش‌ها را از `ProjectRoleDefaults` می‌سازد و **گزارش می‌دهد** کدام سمت‌ها دسترسی داخل پروژه دارند و با روشن شدن قابلیت چه چیزی را از دست می‌دهند. مدیر مستأجر قبل از روشن کردن گزارش را می‌بیند.
3. روشن کردن قابلیت برای هر مستأجر جدا. دسترسی‌های `Project` از دیالوگ سمت‌ها پنهان می‌شوند. ردیف‌های قدیمی **حذف نمی‌شوند** و فقط نادیده گرفته می‌شوند، تا بازگشت ممکن باشد.

## ۸. دسته‌بندی ۸۴ دسترسی PM

- **سراسری (۱۷):** `Projects.View/Create/Remove/ManageAll`، `Strategy.*` (۴)، `ProjectGovernance.Configure`، `Actions.*` (۶)، `ItemDelegation.Manage`، `ProjectStrategyAlignment.View`.
- **داخل پروژه (۶۷):** Waterfall (۷)، Agile (۷)، Risk (۶)، Stakeholder (۵)، Documents (۵)، Progress (۵)، DelayReason (۵)، Deliverables (۴)، Team (۳)، Contracts (۸)، Kpi (۴)، `Projects.Edit/Submit/Delete` (۳)، History (۱)، `ItemDelegation.View/Delegate` (۲)، `ProjectStrategyAlignment.Manage` (۱)، `ProjectWorkflow.Configure` (۱).

این جدول از روی نام و توضیح دسترسی‌ها ساخته شده و کد اندپوینت‌ها (جز `Kpi` و `Actions`) خوانده نشده است. قبل از علامت‌گذاری `Scope = Project` برای هر ماژول، کد همان ماژول باید خوانده و تأیید شود.

## ۹. فازبندی پیشنهادی

| فاز | محتوا | ریسک برای TM/بقیه |
|---|---|---|
| ۱ | `PermissionScope` در هسته، `Scope` در DTO | هیچ (پیش‌فرض `Global`) |
| ۲ | قرارداد `IProjectPermissionResolver` در Core | هیچ (اختیاری) |
| ۳ | ماژول `Nexus.Integrations.ProjectAccess` + جدول‌ها + resolver + API، خاموش | هیچ (هاست‌های دیگر ثبتش نمی‌کنند) |
| ۴ | مهاجرت ماژول به ماژول به `RequireAsync` + تست ترکیبی ۴۰۳ برای هر ماژول | فقط وقتی قابلیت روشن است |
| ۵ | اسکریپت و گزارش مهاجرت داده | |
| ۶ | UI: ماتریس قالب، ماتریس پروژه، پنهان‌کردن دسترسی‌های `Project` از دیالوگ سمت‌ها | |
| ۷ | (بعدی) نقش «مسئول فعالیت» | |

## ۱۰. سؤال‌های باز

1. قاعده‌ی چند نقش برای یک نفر: اجتماع (پیشنهاد فعلی) یا «منع بر همه‌ی نقش‌های همان فرد غالب است»؟
2. آیا ماژول `Actions` بعداً، برای اقدام‌هایی که `ProjectId` دارند، نقش پروژه را هم به‌عنوان منبع بپذیرد؟
3. قرارداد: ماتریس فعلی قرارداد و فاکتور (`AccessMatrixDto`) در فاز ۴ در سیستم جدید ادغام شود یا کنارش بماند؟
4. جایگاه نقش «ناظر» یا «حسابدار پروژه» (نقش سفارشی)، اگر کارفرما بخواهد، پس از فاز ۷.
5. سیاست `ProjectScopedPermissionRequirement` در §۵.۶ باید قبل از شروع فاز ۴ تأیید شود، چون پرریسک‌ترین بخش است.
