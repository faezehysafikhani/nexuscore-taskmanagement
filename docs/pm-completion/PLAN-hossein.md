# پلن حسین — زمان‌بندی (آبشاری و چابک)، تیم پروژه، اقدامات، گزارش پیشرفت

قواعد مشترک، مالکیت فایل‌ها و گردش کار git: [`README.md`](README.md). برنچ: `pm-completation-1405-09-09`.

## محدوده

| بخش | بک‌اند | فرانت |
|---|---|---|
| زمان‌بندی آبشاری | `Nexus.ProjectManagement.Waterfall*` (حدود ۴۹۰۰ خط) | `ScheduleTab`، `planning.ts`، `planningMappers.ts`، `planningLoad.ts`، `planningOps.ts`، `useSCurve.ts`، `MsProject*Modal.tsx` |
| زمان‌بندی چابک | `Nexus.ProjectManagement.Agile*` (حدود ۲۷۰۰ خط) | `KanbanTab`، `SprintsTab`، `useSprintChart.ts` |
| تیم پروژه | `Nexus.ProjectManagement.Team*` | `TeamTab`، `assignmentLimit.ts` |
| اقدامات | `Nexus.Actions*` | `pages/ActionPages.tsx`، `ActionsContext.tsx`، `actions.ts`، `actionMappers.ts`، `ActionsTab`، `components/reports/*` |
| گزارش وضعیت/پیشرفت | فایل‌های `Progress*` در `Nexus.ProjectManagement.Progress*` | `StatusTab` |
| مالک ماژول‌های مشترک | `Nexus.ProjectManagement.Core*`، `Integrations.ProjectCalendar`، `Integrations.ProjectDeletion`، `Integrations.TaskReporting`، `Reporting.Analytics` | — |

## هفته ۰ (روز اول)

- [ ] **گام صفر:** شکستن `components/ProjectTabs.tsx` به یک فایل برای هر تب (بدون تغییر رفتار). یک کامیت. push. به نیما خبر بدهید. (جزئیات در README)
- [ ] در صورت امکان همین کار برای فرم‌های `Modals.tsx`.
- [ ] اجرای محلی بک‌اند (`PM-PostBank-Api` + اسکریپت‌های `docs/upgrade`) و فرانت. ساخت یک پروژه آبشاری و یک پروژه چابک نمونه برای تست.

## مرحله ۱ — بررسی (قبل از کدنویسی)

چک‌لیست ۱۰ مرحله‌ای README را برای هر بخش اجرا کنید و نتیجه را در جدول «یافته‌ها» پایین همین فایل بنویسید.
موارد مشخصی که باید بررسی و تصمیم‌گیری شوند:

### زمان‌بندی آبشاری
- [ ] رفت‌وبرگشت MS Project (import ← ویرایش ← export): وابستگی‌ها، lag، تقویم، وزن‌ها حفظ شوند؟
- [ ] تأثیر تقویم کاری و تعطیلات رسمی روی تاریخ‌ها و float.
- [ ] حالت‌های وزن‌دهی (دستی/زمان/هزینه/پیچیدگی/ترکیبی) و قانون جمع ۱۰۰ هنگام ارسال (`RequireWeightsTotalOnSubmit`).
- [ ] Baseline و «اطلاعات پیشرفت» و منحنی S: خط برنامه و واقعی با جدول زمان‌بندی یکی باشد.
- [ ] گزارش پیشرفت فعالیت ← تأیید/رد ← «پیشرفت تأییدشده هنگام رد» (`IProgressRejectionPolicy`).
- [ ] شکاف ثبت‌شده: **تأییدکننده‌های ۲ و ۳ فعالیت** اضافه نشده‌اند. آیا لازم است، یا زنجیره Workflow کافی است؟ با کارفرما تصمیم بگیرید.
- [ ] حذف فعالیت با زیرفعالیت‌ها و اثر آن روی وزن‌ها و WBS.

### زمان‌بندی چابک
- [ ] چرخه کامل تسک: To-Do ← Doing ← Done با درخواست وضعیت و تأیید.
- [ ] اسپرینت‌ها: تعداد، تاریخ‌ها، `SprintEvent`، نمودار burn-up/burn-down.
- [ ] `AgileChecklistItem` در بک‌اند وجود دارد. آیا در UI استفاده می‌شود؟
- [ ] پیشرفت برنامه/واقعی پروژه چابک در پورتفولیو (`AgileProjectProgressSource`).

### تیم پروژه
- [ ] `GovernanceRole` (نقش‌های راهبری، CRUD کامل در بک‌اند) **در فرانت هیچ استفاده‌ای ندارد**. آیا UI باید آن را داشته باشد؟
- [ ] `RoleTitle` عضو تیم در UI ویرایش و نمایش داده می‌شود؟
- [ ] محدودیت تخصیص (همان شرکت، سقف سلسله‌مراتب، کاربر فعال) در انتخاب عضو تیم.
- [ ] اثر حذف عضو تیم روی فعالیت‌ها، تسک‌ها و اقداماتی که مسئولشان است.

### اقدامات (بخش اقدام + اقدامات مرتبط پروژه)
- [ ] تکرار (روزهای هفته، روز ماه شمسی، ماه‌ها) و لیست occurrence ها.
- [ ] درخواست وضعیت ← تأیید با تأییدکننده‌های ۱ تا ۳ (فاز ۷ وصل شده). تست سرتاسری.
- [ ] تب «اقدامات مرتبط» پروژه: فیلتر درست بر اساس پروژه و منبع (ریسک/ذی‌نفع).
- [ ] قرارداد API ساخت اقدام از روی ریسک/ذی‌نفع (`sourceType`/`sourceId`) را مستند و با نیما نهایی کنید (او از آن استفاده می‌کند).
- [ ] گزارش اقدام (`ProjectActionReport`): نماهای ذخیره‌شده فقط در localStorage مرورگر هستند. آیا باید سمت سرور ذخیره شوند؟
- [ ] حذف و لغو اقدام و اثر آن روی تقویم (`ActionCalendarUsageChecker`).

### گزارش وضعیت/پیشرفت
- [ ] اعداد برنامه/واقعی از زمان‌بندی خوانده شوند (`POST /projects/progress`)، نه ورودی کاربر.

## مرحله ۲ — تکمیل (بر اساس یافته‌ها)

ترتیب پیشنهادی (بیشترین ارزش اول):
1. **زمان‌بندی آبشاری**: بزرگ‌ترین و مهم‌ترین بخش.
2. **زمان‌بندی چابک**
3. **اقدامات**: اول قرارداد API منبع را نهایی کنید و به نیما بدهید.
4. **تیم پروژه** (+ تصمیم درباره GovernanceRole)
5. **گزارش پیشرفت**
6. **اعمال مجوز مالکیت** در ماژول‌های خودتان، بعد از اینکه نیما interface را push کرد.

برای هر مورد: Entity/DTO ← Validator ← Endpoint ← Permission + seed ← SQL + SchemaUpgrade ← تست ← فرانت ← سناریوی سرتاسری ← یک ردیف در لاگ پایین.

## وابستگی به نیما

- ثبت subject type جدید برای تأیید در `Nexus.Integrations.ProjectWorkflow` (مال نیما).
- interface مجوز مالکیت.

## یافته‌ها

| بخش | یافته | تصمیم | وضعیت |
|---|---|---|---|
| | | | |

## لاگ تغییرات بک‌اند (برای انتقال به PLAN.md با عنوان Phase 10)

| کجا | چه چیزی | چرا (نیاز UI) | SQL |
|---|---|---|---|
| Core | `ITaskCenterCountSource` (هر ماژول یکی ثبت می‌کند) + `GET /api/project-management/task-center/count` | عدد قرمز «کارتابل وظایف» در مرورگر از روی همه پروژه‌ها حساب می‌شد؛ حالا یک درخواست کوچک جدا | ندارد |
| Core | `IProjectMembershipReader` (اختیاری؛ پیاده‌سازی در `Integrations.ProjectVisibility` از روی Team) | Portfolio باید بداند کاربر عضو تیم کدام پروژه است، بدون وابستگی به Team | ندارد |
| Waterfall / Agile | `WaterfallTaskCenterCountSource`، `AgileTaskCenterCountSource`؛ متدهای مخزن `ListAssignedLeavesAsync` / `ListAssignedAsync` (با پیش‌فرض NotSupported) | همان قانون قبلی UI: جدید یا عقب‌افتاده، پروژه تأییدشده، بدون درخواست در انتظار تأیید | ندارد |
| Portfolio | `ActionTaskCenterCountSource` (سهم اقدامات در عدد کارتابل) | Actions نباید به Core وابسته شود؛ Portfolio هر دو را می‌شناسد | ندارد |
| Portfolio | `GET /api/portfolio/overview` (DTO فقط با فیلدهای صفحه + `isTeamMember`) | صفحه سبد پروژه‌ها و اقدامات با یک درخواست پر شود، نه ده‌ها درخواست با لیست GUID | ندارد |
| Portfolio | `GET /api/portfolio/counts` (`overdueProjects`) | عدد قرمز «سبد پروژه‌ها و اقدامات» | ندارد |
| Workflow (ماژول نیما — هماهنگ شود) | `GET /api/workflow/approval-center/count`؛ `IWorkflowInstanceRepository.CountInProgressAsync` (پیش‌فرض NotSupported)؛ `IWorkflowInstanceService.CountPendingAsync` | عدد قرمز «تاییدات»: برای کاربر، موارد منتظر او (با جانشینی)؛ برای دارنده `Workflow.Configure` همه موارد در جریان | ندارد |
| تست | `Nexus.CompositionTests/MenuCountsTests.cs` (۵ تست) | | |
