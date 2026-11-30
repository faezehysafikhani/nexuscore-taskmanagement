# تکمیل سامانه مدیریت پروژه (PM-PostBank) — تقسیم کار حسین و نیما

برنچ مشترک در هر دو ریپازیتوری: **`pm-completation-1405-09-09`**
- بک‌اند: `nexuscore-taskmanagement` (هاست: `PM-PostBank-Api`)
- فرانت: `POSTBANKPMUI`

پلن هر نفر: [`PLAN-hossein.md`](PLAN-hossein.md) و [`PLAN-nima.md`](PLAN-nima.md)

## وضعیت فعلی (نقطه شروع)

همه بخش‌ها در بک‌اند ماژول جداگانه دارند و طبق `INTEGRATION.md` فرانت به همه وصل است (فاز ۱ تا ۹ در
`docs/ui-integration/PLAN.md`). پس کار ما **ساختن از صفر نیست**. کار ما این است که هر بخش را
در پروژه آبشاری و چابک بررسی کنیم، کمبودها را پیدا کنیم و تکمیلشان کنیم. شکاف‌هایی که در فازهای قبل
«عمداً اضافه نشد» ثبت شده‌اند، هر کدام به یک نفر سپرده شده‌اند.

## تقسیم کار (یک‌خطی)

| بخش | مسئول | ماژول بک‌اند |
|---|---|---|
| زمان‌بندی پروژه آبشاری (WBS، وابستگی، وزن، Baseline، منحنی S، MS Project) | **حسین** | `Nexus.ProjectManagement.Waterfall` |
| زمان‌بندی پروژه چابک (تسک، اسپرینت، برد، درخواست وضعیت، نمودار) | **حسین** | `Nexus.ProjectManagement.Agile` |
| تیم پروژه | **حسین** | `Nexus.ProjectManagement.Team` |
| اقدامات (بخش اقدام + تب «اقدامات مرتبط» پروژه + گزارش اقدام) | **حسین** | `Nexus.Actions` |
| گزارش وضعیت/پیشرفت پروژه (ProgressUpdate) | **حسین** | `Nexus.ProjectManagement.Progress` (فقط فایل‌های Progress) |
| ریسک پروژه (+ پاسخ و تأیید اجرای پاسخ) | **نیما** | `Nexus.ProjectManagement.Risk` |
| ذی‌نفعان پروژه | **نیما** | `Nexus.ProjectManagement.Stakeholder` |
| دلایل تأخیر | **نیما** | `Nexus.ProjectManagement.Progress` (فقط فایل‌های DelayReason) |
| اسناد پروژه | **نیما** | `Nexus.ProjectManagement.Documents` |
| اطلاعات قرارداد، الحاقیه و صورت‌حساب | **نیما** | `Nexus.ProjectManagement.Contracts` |
| مجوز بر اساس مالکیت (مدیر/مالک پروژه) — طراحی مشترک | **نیما** (طراحی) ← هر دو (اعمال در ماژول خودشان) | لایه Core abstractions |

## مالکیت فایل‌ها (برای جلوگیری از کانفلیکت)

### بک‌اند
| مالک | پوشه‌ها |
|---|---|
| حسین | `Nexus.ProjectManagement.Waterfall*`، `Nexus.ProjectManagement.Agile*`، `Nexus.ProjectManagement.Team*`، `Nexus.Actions*`، `Nexus.ProjectManagement.Core*`، `Nexus.Integrations.ProjectCalendar`، `Nexus.Integrations.ProjectDeletion`، `Nexus.Integrations.TaskReporting`، `Nexus.Reporting.Analytics` |
| نیما | `Nexus.ProjectManagement.Risk*`، `Nexus.ProjectManagement.Stakeholder*`، `Nexus.ProjectManagement.Documents*`، `Nexus.ProjectManagement.Contracts*`، `Nexus.Workflow*`، `Nexus.Integrations.ProjectWorkflow`، `Nexus.Integrations.ProjectGovernance`، `Nexus.ProjectManagement.Delegation*` |
| تقسیم داخل یک ماژول | `Nexus.ProjectManagement.Progress*`: فایل‌های `DelayReason*` مال نیما، فایل‌های `Progress*`/`ProgressUpdate*` مال حسین. فایل‌های مشترک آن (`ProgressDbContext.cs`، `ProgressSchemaUpgrade.cs`، هر دو `DependencyInjection.cs`، `IProgressUnitOfWork.cs`) جزو «فایل‌های مشترک» زیر حساب می‌شوند |

اگر به ماژولی نیاز داشتید که مال نفر دیگر است (مثلاً نیما برای «ساخت اقدام از روی ریسک» به API اقدام
نیاز دارد)، **خودتان تغییرش ندهید**. از مالکش بخواهید، یا یک کامیت کوچک جدا بزنید و قبل از push هماهنگ کنید.

### فرانت
| مالک | فایل‌ها |
|---|---|
| حسین | `services/backend/planning*.ts`، `actions.ts`، `actionMappers.ts`، `directory/planningOps.ts`، `ActionsContext.tsx`، `useSCurve.ts`، `useSprintChart.ts`، `assignmentLimit.ts`، `pages/ActionPages.tsx`، `components/reports/*` (گزارش اقدام)، `MsProject*Modal.tsx` |
| نیما | `services/backend/registers.ts`، `registerMappers.ts`، `registerLoad.ts`، `contracts.ts`، `contractMappers.ts`، `contractLoad.ts`، `governance.ts`، `directory/contractOps.ts`، `GovernanceContext.tsx`، `components/ProjectContractInvoicesTabs.tsx` |

### فایل‌های مشترک (بیشترین خطر کانفلیکت)
- بک‌اند: `PM-PostBank-Api/Program.cs`، `PM-PostBank-Api/appsettings.json` (نقش‌ها و مجوزهای seed)، `NexusCore.sln`،
  `Nexus.Bundles.ProjectManagement/*`، `Directory.Build.props`، `docs/ui-integration/PLAN.md`، `NexusCore.SharedKernel`، فایل‌های مشترک Progress
- فرانت: `components/ProjectTabs.tsx` (همه تب‌ها در یک فایل ۱۶۰۰ خطی!)، `components/Modals.tsx`، `pages/ProjectPages.tsx`،
  `directory/ProjectsContext.tsx`، `types.ts`، `pages.ts` (ترجمه‌ها)، `services/backend/errors.ts`

قواعد کار با فایل‌های مشترک:
1. تغییر فایل مشترک را **در یک کامیت کوچک و جدا** بزنید، نه وسط یک کامیت بزرگ.
2. درست قبل از آن `git pull --rebase`، و درست بعدش push کنید. فایل مشترک را ساعت‌ها تغییرداده‌شده در لوکال نگه ندارید.
3. در `appsettings.json`، `types.ts`، `pages.ts`، `errors.ts` و `NexusCore.sln` موارد جدید را **کنار موارد همان بخش** اضافه کنید، نه همیشه ته فایل.
   (اگر هر دو نفر همیشه ته فایل اضافه کنند، کانفلیکت قطعی است.)
4. در `Program.cs` هر نفر فقط بلوک `pm.<Module>` خودش را تغییر می‌دهد.
5. در گروه/چت خبر بدهید: «دارم Program.cs را تغییر می‌دهم».

## گام صفر (روز اول، قبل از شروع کار موازی روی فرانت) — حسین

`components/ProjectTabs.tsx` را **بدون هیچ تغییر رفتاری** به یک فایل برای هر تب بشکنید
(`components/project-tabs/TeamTab.tsx`، `RisksTab.tsx`، `StakeholdersTab.tsx`، `DelayReasonsTab.tsx`، `DocumentsTab.tsx`،
`ScheduleTab.tsx`، `KanbanTab.tsx`، `SprintsTab.tsx`، `ActionsTab.tsx`، `StatusTab.tsx`) و `ProjectTabs.tsx` فقط re-export کند
تا importها عوض نشوند. همین کار را در صورت امکان برای فرم‌های `Modals.tsx` هم انجام دهید. یک کامیت، یک push، بعد نیما pull کند.
از این به بعد هر نفر فقط فایل تب‌های خودش را باز می‌کند.

## گردش کار git

```bash
# هر روز صبح و درست قبل از هر push
git checkout pm-completation
git pull --rebase origin pm-completation
```
- کامیت‌ها کوچک و موضوعی باشند و پیشوند ماژول داشته باشند: `Risk: ...`، `Waterfall: ...`.
- قبل از push: `dotnet build NexusCore.sln` و `dotnet test` (بک‌اند)، `npm run build` و تست‌ها (فرانت).
- **هرگز** روی `pm-completation-1405-09-09` force-push یا rebase تاریخچه منتشرشده نکنید.
- اگر کاری بیش از یک روز طول می‌کشد، روی برنچ شخصی کار کنید (`pm-completation-1405-09-09-hossein` / `pm-completation-1405-09-09-nima`) و روزانه در `pm-completation-1405-09-09` merge کنید.

## قراردادهای مشترک

- **اسکریپت SQL:** هر تغییر schema یک فایل جدید در `docs/upgrade` با نام `YYYY-MM-DD-<module>-<desc>.sql`
  (مثلاً `2026-12-02-risk-add-owner-link.sql`). additive، idempotent و guarded، همراه «همزاد کدی» در `*SchemaUpgrade.cs` همان ماژول.
  نام فایل‌ها هیچ‌وقت یکی نمی‌شود، پس کانفلیکت ندارد.
- **تست‌ها:** در `NexusCore.Tests` فایل جدید با نام ماژول بسازید (`RiskOwnershipTests.cs`، `WaterfallXxxTests.cs`). فایل‌های `*TestSupport.cs` مشترک‌اند.
- **قانون سازگاری** (از PLAN.md): فیلد/endpoint/جدول جدید additive باشد. رفتار جدید پشت option خاموش‌به‌صورت‌پیش‌فرض باشد که فقط در `PM-PostBank-Api` روشن می‌شود. ماژولی وابستگی اجباری جدید به ماژول دیگر پیدا نکند.
- **لاگ تغییرات:** هر نفر جدول «اضافه‌شده به بک‌اند» را در انتهای پلن خودش پر کند (نه در `PLAN.md` تا آخر کار). در پایان، یک نفر هر دو را با عنوان «Phase 10» به `PLAN.md` منتقل می‌کند.
- **منطق فقط در بک‌اند:** فرانت فقط نمایش می‌دهد و API صدا می‌زند (تصمیم ۱ در PLAN.md).
- **هوش مصنوعی** خارج از محدوده است.

## چک‌لیست بررسی هر بخش (برای هر دو نفر، برای هر بخش، در هر دو نوع پروژه)

1. **فیلدها:** فرم و جدول UI را با DTO/Entity مقایسه کنید. فیلدی که UI نشان می‌دهد ولی بک‌اند ذخیره نمی‌کند یا برعکس؟
2. **اعتبارسنجی:** قانون‌ها در `Validators` بک‌اند باشند. کد خطا با متن فارسی/انگلیسی در `services/backend/errors.ts` باشد.
3. **آبشاری/چابک:** بخش در هر دو نوع پروژه درست نمایش داده و ذخیره شود (`ProjectType`).
4. **تأیید:** subject type در ProjectWorkflow ثبت شده باشد، `*ApprovalEventHandlers` کار کند، مورد در کارتابل تأیید ظاهر شود، و رد/تأیید وضعیت را درست برگرداند.
5. **مجوزها:** در `Permissions/*` تعریف و به نقش‌های Project Manager / Project Team در `appsettings.json` داده شده باشد.
6. **حذف:** حذف پروژه با `*ProjectDeletionParticipant` درست جلوگیری یا پاک‌سازی کند. حذف خود آیتم هم درست کار کند.
7. **لیست دسته‌ای:** `for-projects` برای کارتابل/داشبورد کار کند.
8. **مالکیت:** چه کسی می‌تواند ویرایش کند (مدیر پروژه / مالک / عضو تیم / ادمین)؟ فعلاً فقط بر اساس permission کنترل می‌شود.
9. **SQL + SchemaUpgrade + تست.**
10. **سناریوی سرتاسری** در UI: ساخت ← ویرایش ← ارسال برای تأیید ← تأیید/رد ← حذف.

نتیجه بررسی هر بخش را در جدول «یافته‌ها» در پلن خودتان بنویسید، قبل از اینکه شروع به کدنویسی کنید.

## نقاط تماس بین دو نفر (API هایی که از هم استفاده می‌کنید)

| از | به | چه چیزی | قاعده |
|---|---|---|---|
| ریسک/ذی‌نفع (نیما) | اقدامات (حسین) | ساخت اقدام از روی ریسک/ذی‌نفع (`sourceType`/`sourceId`) | قرارداد API در اختیار حسین. نیما فقط صدا می‌زند. تغییر در شکل `sourceType` با هماهنگی |
| دلایل تأخیر (نیما) | زمان‌بندی (حسین) | اگر دلیل تأخیر به فعالیت/تسک وصل شود | بدون وابستگی ماژول: فقط شناسه مات (`activityId`) ذخیره شود یا از طریق یک Integration |
| قرارداد (نیما) | زمان‌بندی (حسین) | اگر صورت‌حساب به پیشرفت/فعالیت وصل شود | همان قاعده |
| مجوز مالکیت (نیما) | همه ماژول‌ها | interface مشترک | نیما اول interface را push کند، بعد هر نفر در ماژول‌های خودش اعمال کند |
| همه | Workflow (نیما) | subject type جدید برای تأیید | درخواست به نیما، یا کامیت کوچک جدا |
| همه | Core (حسین) | تغییر در `Project` یا `IProjectProgressSource` | درخواست به حسین |
