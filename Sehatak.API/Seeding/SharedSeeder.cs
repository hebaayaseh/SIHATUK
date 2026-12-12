using System.Text;
using Sehatak.Application.Common;
using Sehatak.Domain.Entities.SharedEntities;
using Sehatak.Domain.Enums;
using Sehatak.Domain.Enums.SharedEnums;
using Sehatak.Infrastructure.Data;

namespace Sehatak.API.Seeding;

internal static class SharedSeeder
{
    public static async Task<List<SeededCenter>> SeedAsync(SharedDbContext db, string pwdHash, StringBuilder accounts)
    {
        var nowUtc = DateTime.UtcNow;
        var today = ClinicClock.Today;

        // ---------- Super admin ----------
        var superAdmin = new SuperAdmin
        {
            Name = "مدير المنصة",
            Email = "superadmin@sehatak-demo.com",
            phone = "0599000001",
            role = userRole.SuperAdmin,
            PasswordHash = pwdHash,
            CreateAt = nowUtc.AddDays(-120),
            IsActive = true
        };
        db.SuperAdmins.Add(superAdmin);
        await db.SaveChangesAsync();

        accounts.AppendLine("## السوبر أدمن");
        accounts.AppendLine($"- {superAdmin.Name}: `{superAdmin.Email}`");
        accounts.AppendLine();

        // ---------- Platform features ----------
        var featureDefs = new (string Name, string Desc)[]
        {
            ("OnlineConsultation", "الاستشارات الطبية عن بعد بالفيديو"),
            ("StaffChat", "محادثات داخلية بين طاقم المركز"),
            ("WhatsappNotif", "إشعارات واتساب للمرضى"),
            ("LabAI", "ملخصات نتائج المختبر بالذكاء الاصطناعي"),
            ("Waitlist", "قائمة الانتظار للمواعيد"),
            ("MedicationReminders", "تذكير المرضى بمواعيد الأدوية"),
            ("FinancialReports", "التقارير المالية للمركز"),
        };
        var features = featureDefs.Select(f => new PlatformFeature { NameOfFeature = f.Name, Description = f.Desc }).ToList();
        db.PlatformFeatures.AddRange(features);
        await db.SaveChangesAsync();

        // ---------- Plans ----------
        var basic = new SubscriptionPlan { Name = "الباقة الأساسية", Price = 150m, DurationDays = 30, IsActive = true };
        var standard = new SubscriptionPlan { Name = "الباقة المتقدمة", Price = 400m, DurationDays = 90, IsActive = true };
        var premium = new SubscriptionPlan { Name = "الباقة المتميزة", Price = 1400m, DurationDays = 365, IsActive = true };
        db.SubscriptionPlans.AddRange(basic, standard, premium);
        await db.SaveChangesAsync();

        void LinkPlan(SubscriptionPlan plan, int count)
        {
            foreach (var f in features.Take(count))
                db.PlanFeatures.Add(new PlanFeature { PlanId = plan.Id, FeatureId = f.Id });
        }
        LinkPlan(basic, 2);
        LinkPlan(standard, 5);
        LinkPlan(premium, features.Count);
        await db.SaveChangesAsync();

        // ---------- Centers ----------
        var centerDefs = new[]
        {
            new { Name = "مركز الشفاء الطبي", Slug = "al-shifa-medical", City = "نابلس", Address = "نابلس - شارع رفيديا - بجانب المستشفى الوطني", Phone = "092345678", Queue = false, Prepay = false, Plan = standard, Admin = "admin.c1@sehatak-demo.com", AdminPhone = "0599100001" },
            new { Name = "مركز الأمل الصحي", Slug = "al-amal-health", City = "رام الله", Address = "رام الله - شارع الإرسال - عمارة الأمل", Phone = "022987654", Queue = false, Prepay = false, Plan = premium, Admin = "admin.c2@sehatak-demo.com", AdminPhone = "0599200001" },
        };

        var result = new List<SeededCenter>();
        int idx = 0;
        foreach (var def in centerDefs)
        {
            idx++;
            var center = new MedicalCenter
            {
                Name = def.Name,
                UniqueUrl = def.Slug,
                Phone = def.Phone,
                Address = def.Address,
                LogoUrl = $"https://ui-avatars.com/api/?name={def.Slug.Replace("-", "+")}&size=256&background=0D9488&color=ffffff&bold=true",
                BookingType = def.Queue ? BookingType.Queue : BookingType.TimeSlot,
                RequiresPrepayment = def.Prepay,
                PrepaymentAmount = def.Prepay ? 20m : 0m,
                RefundPolicyHours = 24,
                PartialRefundPercent = def.Prepay ? 50m : 0m,
                CenterStatus = CenterStatus.Active,
                CreatedAt = nowUtc.AddDays(-100),
                AddedBySuperAdminId = superAdmin.Id,
                AdminEmail = def.Admin,
                AdminWhatsappNumber = def.AdminPhone
            };
            db.MedicalCenters.Add(center);
            await db.SaveChangesAsync();

            // الميزات حسب الباقة
            var planFeatureIds = db.PlanFeatures.Where(p => p.PlanId == def.Plan.Id).Select(p => p.FeatureId).ToList();
            foreach (var fid in planFeatureIds)
                db.CenterFeatures.Add(new CenterFeature { CenterId = center.Id, FeatureId = fid, IsEnabled = true });

            // الاشتراك الحالي
            var start = today.AddDays(-20);
            var sub = new CenterSubscription
            {
                CenterId = center.Id,
                PlanId = def.Plan.Id,
                StartDate = start,
                EndDate = start.AddDays(def.Plan.DurationDays),
                Status = SubscriptionStatus.Active,
                AmountPaid = def.Plan.Price,
                PaymentReference = $"BNK-{2026}{idx:00}-001"
            };
            db.CenterSubscriptions.Add(sub);

            // اشتراك سابق منتهي (للسجل)
            var oldSub = new CenterSubscription
            {
                CenterId = center.Id,
                PlanId = basic.Id,
                StartDate = today.AddDays(-80),
                EndDate = today.AddDays(-50),
                Status = SubscriptionStatus.Expired,
                AmountPaid = basic.Price,
                PaymentReference = $"BNK-{2026}{idx:00}-000"
            };
            db.CenterSubscriptions.Add(oldSub);
            await db.SaveChangesAsync();

            db.subscriptionPayments.Add(new SubscriptionPayment
            {
                CenterId = center.Id,
                SubscriptionId = oldSub.Id,
                Amount = basic.Price,
                PaymentMethod = "bank_transfer",
                ReferenceNumber = oldSub.PaymentReference,
                PaidAt = nowUtc.AddDays(-80),
                RecordedBySuperAdminId = superAdmin.Id,
                Notes = "الدفعة الأولى - الباقة الأساسية"
            });
            db.subscriptionPayments.Add(new SubscriptionPayment
            {
                CenterId = center.Id,
                SubscriptionId = sub.Id,
                Amount = def.Plan.Price,
                PaymentMethod = idx == 1 ? "cash" : "bank_transfer",
                ReferenceNumber = sub.PaymentReference,
                PaidAt = nowUtc.AddDays(-20),
                RecordedBySuperAdminId = superAdmin.Id,
                Notes = $"تجديد الاشتراك - {def.Plan.Name}"
            });
            await db.SaveChangesAsync();

            result.Add(new SeededCenter
            {
                Id = center.Id,
                Name = center.Name,
                Slug = def.Slug,
                Index = idx,
                QueueMode = def.Queue,
                Prepay = def.Prepay,
                PrepayAmount = center.PrepaymentAmount,
                City = def.City
            });
        }

        // ---------- Registration requests ----------
        var reqs = new List<CenterRegistrationRequest>
        {
            new() { CenterName = "مركز الشفاء الطبي", CenterAddress = "نابلس", CenterPhone = "092345678", AdminFirstName = "رامي", AdminLastName = "الصالحي", AdminEmail = "admin.c1@sehatak-demo.com", AdminPhone = "0599100001", PasswordHash = pwdHash, Status = CenterRegistrationStatus.Approved, RequestedAt = nowUtc.AddDays(-105), ReviewedAt = nowUtc.AddDays(-104), ReviewedBySuperAdminId = superAdmin.Id, CreatedCenterId = result[0].Id, PlanId = standard.Id },
            new() { CenterName = "مركز الأمل الصحي", CenterAddress = "رام الله", CenterPhone = "022987654", AdminFirstName = "هبة", AdminLastName = "الدجاني", AdminEmail = "admin.c2@sehatak-demo.com", AdminPhone = "0599200001", PasswordHash = pwdHash, Status = CenterRegistrationStatus.Approved, RequestedAt = nowUtc.AddDays(-102), ReviewedAt = nowUtc.AddDays(-101), ReviewedBySuperAdminId = superAdmin.Id, CreatedCenterId = result[1].Id, PlanId = premium.Id, RequiresPrepayment = false, PrepaymentAmount = 0m, RefundPolicyHours = 24, PartialRefundPercent = 0m },
            new() { CenterName = "مركز النور للعيون", CenterAddress = "الخليل - وسط البلد", CenterPhone = "022111222", AdminFirstName = "نضال", AdminLastName = "أبو عرفة", AdminEmail = "nidal@noor-eyes.example.com", AdminPhone = "0598111222", PasswordHash = pwdHash, Status = CenterRegistrationStatus.Pending, RequestedAt = nowUtc.AddDays(-2), PlanId = basic.Id },
            new() { CenterName = "عيادات السلام", CenterAddress = "بيت لحم - شارع النجمة", CenterPhone = "022333444", AdminFirstName = "جورج", AdminLastName = "قمصية", AdminEmail = "george@salam-clinics.example.com", AdminPhone = "0597333444", PasswordHash = pwdHash, Status = CenterRegistrationStatus.Pending, RequestedAt = nowUtc.AddDays(-1), PlanId = standard.Id, RequiresPrepayment = true, PrepaymentAmount = 30m, RefundPolicyHours = 12, PartialRefundPercent = 30m },
            new() { CenterName = "مختبر الحياة", CenterAddress = "جنين", CenterPhone = "042555666", AdminFirstName = "سامي", AdminLastName = "كميل", AdminEmail = "sami@hayat-lab.example.com", AdminPhone = "0596555666", PasswordHash = pwdHash, Status = CenterRegistrationStatus.Rejected, RequestedAt = nowUtc.AddDays(-30), ReviewedAt = nowUtc.AddDays(-29), ReviewedBySuperAdminId = superAdmin.Id, RejectionReason = "بيانات الترخيص غير مكتملة، يرجى إعادة التقديم مع صورة الترخيص", PlanId = basic.Id },
        };
        db.centerRegistrationRequests.AddRange(reqs);
        await db.SaveChangesAsync();

        // ---------- Feedbacks + notifications ----------
        var feedbacks = new List<Feedback>
        {
            new() { CenterId = result[0].Id, SenderUserId = 1, SenderRole = "Admin", SenderName = "رامي الصالحي", SenderEmail = "admin.c1@sehatak-demo.com", SenderPhone = "0599100001", Type = FeedbackType.Bug, Subject = "تأخر ظهور الإشعارات", Message = "الإشعارات بتوصل متأخرة لبعض المرضى بعد حجز الموعد.", Status = FeedbackStatus.InProgress, CreatedAt = nowUtc.AddDays(-6), UpdatedAt = nowUtc.AddDays(-5) },
            new() { CenterId = result[1].Id, SenderUserId = 1, SenderRole = "Admin", SenderName = "هبة الدجاني", SenderEmail = "admin.c2@sehatak-demo.com", Type = FeedbackType.Suggestion, Subject = "تقرير شهري مطبوع", Message = "نقترح إضافة تصدير التقرير المالي الشهري كملف PDF.", Status = FeedbackStatus.New, CreatedAt = nowUtc.AddDays(-3) },
            new() { CenterId = result[0].Id, SenderUserId = 5, SenderRole = "Receptionist", SenderName = "منى حجازي", SenderEmail = "mona.hijazi.c1@sehatak-demo.com", Type = FeedbackType.Help, Subject = "كيف أغيّر موعد مريض؟", Message = "بدي أعرف خطوات تأجيل موعد مريض لأكتر من مرة.", Status = FeedbackStatus.Resolved, CreatedAt = nowUtc.AddDays(-12), UpdatedAt = nowUtc.AddDays(-11), Reply = "يمكنك تأجيل الموعد من شاشة المواعيد عبر خيار (تأجيل)، وبيتم إشعار المريض تلقائياً.", RepliedAt = nowUtc.AddDays(-11), RepliedBySuperAdminId = superAdmin.Id },
            new() { CenterId = null, SenderUserId = null, SenderRole = null, SenderName = "زائر", SenderEmail = "visitor@example.com", Type = FeedbackType.Other, Subject = "استفسار عن الأسعار", Message = "بدنا نعرف تفاصيل الباقات المتاحة للمراكز الجديدة.", Status = FeedbackStatus.New, CreatedAt = nowUtc.AddDays(-1) },
        };
        db.Feedbacks.AddRange(feedbacks);
        await db.SaveChangesAsync();

        foreach (var f in feedbacks.Where(f => f.Status != FeedbackStatus.Resolved))
        {
            db.SuperAdminNotifications.Add(new SuperAdminNotification
            {
                SuperAdminId = superAdmin.Id,
                FeedbackId = f.Id,
                Message = $"ملاحظة جديدة: {f.Subject}",
                IsRead = false,
                CreatedAt = f.CreatedAt
            });
        }
        db.SuperAdminNotifications.Add(new SuperAdminNotification
        {
            SuperAdminId = superAdmin.Id,
            Message = "طلب تسجيل مركز جديد بانتظار المراجعة: مركز النور للعيون",
            IsRead = false,
            CreatedAt = nowUtc.AddDays(-2)
        });
        await db.SaveChangesAsync();

        return result;
    }
}
