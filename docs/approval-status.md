# وضعیت تأیید (Approval Status)

نمای فقط‌خواندنی مراحل، تأییدکنندگان و تاریخچهٔ درخواست تأیید یک المان پروژه.

- **API**: `GET /api/integrations/project-workflow/projects/{projectId}/approval-status?subjectType=&subjectId=` — یک پاسخ تجمیعی؛ بدون جدول یا تغییر در موتور.
- **صحت‌سنجی**: `IApprovalSubjectLocator` (هر ماژول یکی) مشخص می‌کند المان به کدام پروژه تعلق دارد؛ اگر با `projectId` نخواند، همان پاسخ «یافت نشد» داده می‌شود. مجوز: `Workflow.View` سراسری + `<Module>.View` در همان پروژه (برای منشور: دید پروژه).
- **وفاداری به snapshot**: مراحل از `StepsSnapshot` خود درخواست خوانده می‌شود، نه تنظیمات فعلی. درخواست‌های قبلی (مثلاً پیش از رد) جدا و انتخاب‌پذیرند.
- **پوشش**: Project (منشور)، ProjectSchedule، Risk، Stakeholder، ProgressUpdate، DelayReason، ProjectDocument، AgileTask. قراردادها و اقدامات هنوز locator ندارند.
- **محدودیت‌ها**: شمارهٔ درخواست و کلید نقش در snapshot ذخیره نمی‌شود؛ زمان دریافت هر مرحله از تصمیم مرحلهٔ قبل مشتق می‌شود؛ زمان لغو ثبت نمی‌شود.
