using Sehatak.Domain.Entities.General;
using Sehatak.Domain.Entities.TenantEntities;
using Sehatak.Domain.Enums;

namespace Sehatak.API.Seeding;

internal sealed partial class TenantSeeder
{
    // ===================== 9) الطوارئ =====================
    private async Task EmergencyAsync()
    {
        var amounts = new[] { 100m, 150m, 200m, 120m, 250m, 180m };
        for (int i = 0; i < 6; i++)
        {
            var male = i % 2 == 0;
            var created = nowUtc.AddDays(-rnd.Next(1, 30)).AddHours(-rnd.Next(0, 10));
            db.EmergencyCases.Add(new EmergencyCase
            {
                PatientName = (male ? Pick(MaleFirst) : Pick(FemaleFirst)) + " " + Pick(LastNames),
                DoctorUserId = generalDoctor.Id,
                ReceptionistId = Pick(receptionists).Id,
                IsInsurance = i % 3 == 0,
                AmountPaid = amounts[i],
                CreatedAt = created,
                UpdatedAt = created
            });
        }
        await db.SaveChangesAsync();
    }

    // ===================== 10) المالية: مصاريف ورواتب =====================
    private async Task FinanceAsync()
    {
        var expenseDefs = new (string Name, ExpenseSection Section, decimal Min, decimal Max)[]
        {
            ("إيجار المركز", ExpenseSection.Center, 3500, 3500),
            ("فاتورة الكهرباء", ExpenseSection.Center, 400, 700),
            ("فاتورة الإنترنت والاتصالات", ExpenseSection.Center, 150, 150),
            ("خدمات النظافة", ExpenseSection.Center, 600, 600),
            ("مستلزمات الطب العام", ExpenseSection.GeneralMedicine, 300, 900),
            ("كواشف مخبرية", ExpenseSection.Lab, 500, 1500),
            ("صيانة أجهزة التخصصات", ExpenseSection.Specialty, 400, 1200),
        };
        for (int m = 0; m < 3; m++)
        {
            var monthStart = new DateOnly(today.AddMonths(-m).Year, today.AddMonths(-m).Month, 1);
            foreach (var e in expenseDefs)
            {
                var day = Math.Min(rnd.Next(1, 26), DateTime.DaysInMonth(monthStart.Year, monthStart.Month));
                var date = monthStart.AddDays(day - 1);
                if (date > today) date = today;
                db.Expenses.Add(new Expense
                {
                    Name = e.Name,
                    Section = e.Section,
                    Amount = Math.Round(e.Min + (decimal)rnd.NextDouble() * (e.Max - e.Min), 0),
                    ExpenseDate = date,
                    CreatedByUserId = admin.Id,
                    CreatedAt = date.ToDateTime(new TimeOnly(12, 0))
                });
            }
        }

        for (int m = 0; m < 3; m++)
        {
            var d = today.AddMonths(-m);
            db.MonthlySalaries.Add(new MonthlySalary { Year = d.Year, Month = d.Month, Category = SalaryCategory.GeneralMedicine, Amount = 12000m, UpdatedByUserId = admin.Id, UpdatedAt = nowUtc.AddDays(-m * 30) });
            db.MonthlySalaries.Add(new MonthlySalary { Year = d.Year, Month = d.Month, Category = SalaryCategory.Lab, Amount = 6500m, UpdatedByUserId = admin.Id, UpdatedAt = nowUtc.AddDays(-m * 30) });
            db.MonthlySalaries.Add(new MonthlySalary { Year = d.Year, Month = d.Month, Category = SalaryCategory.Nursing, Amount = 7000m, UpdatedByUserId = admin.Id, UpdatedAt = nowUtc.AddDays(-m * 30) });
            foreach (var doc in doctors)
            {
                db.DoctorSalaries.Add(new DoctorSalary
                {
                    DoctorId = doc.Doc.Id,
                    Year = d.Year,
                    Month = d.Month,
                    Amount = 5000m + 500m * (doc.Dept % 4),
                    UpdatedByUserId = admin.Id,
                    UpdatedAt = nowUtc.AddDays(-m * 30)
                });
            }
        }
        await db.SaveChangesAsync();
    }

    // ===================== 11) إشعارات، محادثات، تذكير أدوية، سجل تدقيق =====================
    private async Task CommunicationAsync()
    {
        // تذكير الأدوية
        var meds = new (string Name, string Note)[]
        {
            ("ميتفورمين 500 ملغ", "مع الطعام"), ("أملوديبين 5 ملغ", "صباحًا"), ("فيتامين D3", "بعد الفطور"),
            ("أوميبرازول 20 ملغ", "قبل الفطور بنصف ساعة"), ("حمض الفوليك", "يوميًا"), ("فيتامين C", "بعد الغداء"),
            ("أموكسيسيلين 500 ملغ", "كل 8 ساعات"), ("باراسيتامول 500 ملغ", "عند الحاجة"), ("أوميغا 3", "مع الغداء"),
            ("حديد", "مساءً بعيدًا عن الشاي"), ("كالسيوم", "قبل النوم"), ("إنسولين", "حسب تعليمات الطبيب"),
        };
        for (int i = 0; i < meds.Length; i++)
        {
            db.MedicationReminders.Add(new MedicationReminder
            {
                PatientId = patients[i * 2 % patients.Count].patientId,
                MedicationName = meds[i].Name,
                ReminderTime = i % 2 == 0 ? new TimeOnly(8, 0) : new TimeOnly(20, 0),
                Days = i % 3 == 0 ? ReminderDays.All : ReminderDays.Sunday | ReminderDays.Tuesday | ReminderDays.Thursday,
                StartDate = today.AddDays(-10),
                EndDate = today.AddDays(20),
                IsActive = i != 7,
                LastNotifiedDate = i % 2 == 0 ? today.AddDays(-1) : null,
                Notes = meds[i].Note
            });
        }

        // إشعارات
        void Notify(int userId, NotificationType type, string msg, int minutesAgo, bool read)
            => db.Notifications.Add(new Notification { UserId = userId, Type = type, Message = msg, IsRead = read, CreatedAt = nowUtc.AddMinutes(-minutesAgo) });

        for (int i = 0; i < 20; i++)
        {
            var u = patientUsers[i];
            Notify(u.Id, NotificationType.Appointment, "تم تأكيد موعدك بنجاح. نراك قريبًا.", rnd.Next(60, 4000), rnd.NextDouble() < 0.5);
            Notify(u.Id, NotificationType.Reminder, "تذكير: لديك موعد غدًا، يرجى الحضور قبل 10 دقائق.", rnd.Next(30, 2000), rnd.NextDouble() < 0.5);
            if (i % 2 == 0) Notify(u.Id, NotificationType.LabResult, "نتائج تحاليلك جاهزة، يمكنك الاطلاع عليها من التطبيق.", rnd.Next(100, 6000), false);
            if (i % 3 == 0) Notify(u.Id, NotificationType.MedicationReminder, "حان وقت تناول دوائك.", rnd.Next(10, 600), false);
            if (i % 5 == 0) Notify(u.Id, NotificationType.Cancellation, "تم إلغاء موعدك بناءً على طلبك.", rnd.Next(500, 9000), true);
            if (i % 7 == 0) Notify(u.Id, NotificationType.Waitlist, "تم توفير موعد مناسب لك من قائمة الانتظار.", rnd.Next(100, 3000), false);
        }
        foreach (var d in doctors)
        {
            Notify(d.User.Id, NotificationType.Appointment, "لديك مريض جديد محجوز لهذا اليوم.", rnd.Next(30, 1500), false);
            Notify(d.User.Id, NotificationType.System, "تم تحديث جدول دوامك للأسبوع القادم.", rnd.Next(500, 5000), true);
        }
        foreach (var r in receptionists)
        {
            Notify(r.Id, NotificationType.Appointment, "حجز جديد بانتظار التأكيد.", rnd.Next(10, 600), false);
            Notify(r.Id, NotificationType.Waitlist, "يوجد مرضى في قائمة الانتظار لهذا الأسبوع.", rnd.Next(100, 2000), false);
            Notify(r.Id, NotificationType.Shift, "تم تحديد دوامك للأسبوع القادم.", rnd.Next(1000, 6000), true);
        }
        foreach (var l in labTechs)
            Notify(l.Id, NotificationType.LabResult, "طلب تحليل جديد بانتظار سحب العينة.", rnd.Next(20, 900), false);
        foreach (var n in nurses)
            Notify(n.Id, NotificationType.Shift, "تذكير: دوامك يبدأ غدًا.", rnd.Next(100, 2000), false);
        Notify(admin.Id, NotificationType.System, "اشتراك المركز فعّال. نتمنى لكم تجربة موفقة.", 5000, true);
        Notify(admin.Id, NotificationType.Feedback, "تم الرد على ملاحظتك من فريق المنصة.", 700, false);
        await db.SaveChangesAsync();

        // محادثات داخلية بين الطاقم
        var threads = new List<(User A, User B, string[] Lines)>
        {
            (receptionists[0], doctors[0].User, new[] { "دكتور، المريض محمد وصل وهو بالانتظار.", "تمام، ادخليه بعد المريض الحالي.", "حاضر، أبلغته.", "شكرًا منى." }),
            (receptionists[1], doctors[3].User, new[] { "في حالة طارئة بدها كشف سريع، ممكن؟", "نعم، أرسليها لعيادتي الآن.", "تم." }),
            (admin, receptionists[0], new[] { "منى، تأكدي من تأكيد مواعيد بكرة اليوم.", "تم، باقي موعدين بانتظار رد المرضى.", "ممتاز، ذكّريهم بالهاتف.", "حاضر." }),
            (nurses[0], generalDoctor, new[] { "دكتور وليد، المريض بالغرفة 2 ضغطه مرتفع.", "قياسه كم؟", "160/100.", "جاي حالًا." }),
            (labTechs[0], doctors[1].User, new[] { "دكتورة ليلى، نتائج المريضة جاهزة.", "شكرًا جهاد، رفعتها على النظام؟", "أكيد، بتلاقيها بالسجل الطبي." }),
            (admin, doctors[2].User, new[] { "دكتور خالد، بدنا نغيّر جدولك يوم الأربعاء.", "ما في مشكلة، شو الوقت المقترح؟", "من 10 للـ 2.", "تمام، موافق." }),
        };
        int tcount = 0;
        foreach (var t in threads)
        {
            var baseMin = 4000 - 500 * tcount;
            for (int k = 0; k < t.Lines.Length; k++)
            {
                var fromA = k % 2 == 0;
                db.Chats.Add(new Chat
                {
                    SenderId = fromA ? t.A.Id : t.B.Id,
                    ReceiverId = fromA ? t.B.Id : t.A.Id,
                    Message = t.Lines[k],
                    SentAt = nowUtc.AddMinutes(-(baseMin - k * 7)),
                    IsRead = k < t.Lines.Length - 1 || tcount % 2 == 0
                });
            }
            tcount++;
        }

        // سجل التدقيق
        var audits = new (string Action, string Entity, string New)[]
        {
            ("UpdatePrice", "ServicePrice", "{\"ServiceName\":\"كشفية طبية\",\"Price\":60}"),
            ("RegisterDoctor", "User", "{\"firstName\":\"أحمد\",\"Specialization\":\"طب باطني\"}"),
            ("UpdateDepartment", "Department", "{\"Name\":\"العيون\"}"),
            ("CreateExpense", "Expense", "{\"Name\":\"إيجار المركز\",\"Amount\":3500}"),
            ("UpdateSalary", "MonthlySalary", "{\"Category\":\"Lab\",\"Amount\":6500}"),
            ("AddStaff", "User", "{\"role\":\"Receptionist\"}"),
        };
        for (int i = 0; i < audits.Length; i++)
        {
            db.AuditLogs.Add(new AuditLog
            {
                UserId = admin.Id,
                Action = audits[i].Action,
                EntityType = audits[i].Entity,
                EntityId = i + 1,
                NewValue = audits[i].New,
                CreatedAt = nowUtc.AddDays(-i - 1)
            });
        }
        await db.SaveChangesAsync();
    }

    // ===================== ملف الحسابات =====================
    private void WriteAccounts()
    {
        acc.AppendLine($"## {c.Name} (رقم المركز: {c.Id}) — الحجز: {(c.QueueMode ? "بالدور (Queue)" : "بالموعد (TimeSlot)")}{(c.Prepay ? "، دفعة مقدمة مفعّلة" : "")}");
        acc.AppendLine($"- الأدمن: `{admin.email}`");
        acc.AppendLine($"- موظف استقبال: `{receptionists[0].email}` ، `{receptionists[1].email}`");
        acc.AppendLine($"- فني مختبر: `{labTechs[0].email}`");
        acc.AppendLine($"- ممرض: `{nurses[0].email}`");
        acc.AppendLine($"- طبيب عام (طوارئ): `{generalDoctor.email}`");
        acc.AppendLine($"- أطباء ({doctors.Count}): " + string.Join("، ", doctors.Take(4).Select(d => $"`{d.User.email}`")) + " ...");
        acc.AppendLine($"- مرضى: `patient01@sehatak-demo.com` ... `patient{patientUsers.Count:00}@sehatak-demo.com` (patient01 إلى patient06 عندهم أبناء مسجلين)");
        acc.AppendLine();
    }
}
