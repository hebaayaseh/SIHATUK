using System.Text;
using Sehatak.Application.Common;
using Sehatak.Domain.Entities;
using Sehatak.Domain.Entities.General;
using Sehatak.Domain.Entities.TenantEntities;
using Sehatak.Domain.Enums;
using Sehatak.Infrastructure.Data;

namespace Sehatak.API.Seeding;

/// <summary>بيانات مركز واحد (قاعدة المركز). مقسّمة على 3 ملفات partial.</summary>
internal sealed partial class TenantSeeder
{
    private readonly TenantDbContext db;
    private readonly SeededCenter c;
    private readonly string pwd;
    private readonly StringBuilder acc;
    private readonly Random rnd;
    private readonly DateOnly today;
    private readonly DateTime nowLocal;
    private readonly DateTime nowUtc;
    private int phoneSeq;

    // البيانات الأساسية بعد الإنشاء
    private List<Department> depts = new();
    private List<(User User, Doctor Doc, int Dept)> doctors = new();
    private List<User> receptionists = new();
    private List<User> labTechs = new();
    private List<User> nurses = new();
    private User admin = null!;
    private User generalDoctor = null!;
    private List<User> patientUsers = new();
    private List<Patient> patients = new();
    private List<Patient> subPatients = new();
    private readonly Dictionary<ServiceType, ServicePrice> singlePrices = new();
    private List<ServicePrice> labServices = new();
    private List<ServicePrice> supplies = new();
    private List<Appointment> appointments = new();

    private TenantSeeder(TenantDbContext db, SeededCenter c, string pwd, StringBuilder acc)
    {
        this.db = db;
        this.c = c;
        this.pwd = pwd;
        this.acc = acc;
        rnd = new Random(1000 + c.Index);
        today = ClinicClock.Today;
        nowLocal = ClinicClock.Now;
        nowUtc = DateTime.UtcNow;
    }

    public static async Task SeedAsync(TenantDbContext db, SeededCenter center, string pwdHash, StringBuilder accounts)
    {
        var s = new TenantSeeder(db, center, pwdHash, accounts);
        await s.CatalogAsync();
        await s.PeopleAsync();
        await s.SchedulesAsync();
        await s.PatientsAsync();
        await s.AppointmentsAsync();
        await s.AppointmentExtrasAsync();
        await s.ConsultationsAsync();
        await s.LabAsync();
        await s.EmergencyAsync();
        await s.FinanceAsync();
        await s.CommunicationAsync();
        s.WriteAccounts();
    }

    // ===================== أدوات مساعدة =====================
    private T Pick<T>(IReadOnlyList<T> list) => list[rnd.Next(list.Count)];
    private string NextPhone(string prefix) => prefix + (100000 + ++phoneSeq);
    private string Email(string slug) => $"{slug}.c{c.Index}@sehatak-demo.com";
    private static readonly HashSet<string> FemaleStaff = new() { "هبة", "منى", "إسراء", "نادين" };

    private void GiveStaffPhotos(IEnumerable<User> staff)
    {
        int n = 90 + (c.Index - 1) * 4;   // 90..97 بدون تكرار مع الدكاترة والمرضى
        foreach (var u in staff)
        {
            var g = FemaleStaff.Contains(u.firstName) ? "women" : "men";
            u.ProfileImageUrl = $"https://randomuser.me/api/portraits/{g}/{n++}.jpg";
        }
    }
    private User MakeUser(string first, string last, string email, userRole role)
        => new()
        {
            firstName = first,
            lastName = last,
            email = email,
            passwordHash = pwd,
            phoneNumber = NextPhone("0599"),
            address = $"{c.City} - {Pick(Streets)}",
            city = c.City,
            role = role,
            createdAt = nowUtc.AddDays(-90),
            isActive = true,
            lastLogin = nowUtc.AddDays(-rnd.Next(0, 4))
        };

    // ===================== أسماء وبيانات نصية =====================
    private static readonly string[] MaleFirst = { "محمد", "أحمد", "محمود", "خالد", "عمر", "يوسف", "إبراهيم", "عبد الله", "سامر", "بلال", "ياسر", "حسام", "ناصر", "زياد", "أنس", "مجد", "طارق", "ليث", "وسام", "رائد" };
    private static readonly string[] FemaleFirst = { "فاطمة", "مريم", "سارة", "ليلى", "هدى", "رنا", "دانا", "آية", "نور", "لينا", "ريم", "سلمى", "هبة", "إيمان", "رزان", "شهد", "تالا", "جمانة", "أسيل", "ديمة" };
    private static readonly string[] LastNames = { "الخطيب", "حمدان", "النابلسي", "عودة", "شحادة", "القاسم", "زيدان", "البرغوثي", "الجعبري", "عيسى", "الكرمي", "دويكات", "صالح", "أبو زيد", "المصري", "الشريف", "عبيد", "طوباسي", "عطياني", "سليمان" };
    private static readonly string[] Streets = { "شارع الجامعة", "شارع الملك فيصل", "حي الشرقية", "شارع المدارس", "دوار المنارة", "شارع القدس", "حي الجبل", "شارع الأمير" };

    private static readonly (string Name, string Desc, string[] Specs)[] DeptDefs =
    {
        ("الباطنية", "تشخيص وعلاج أمراض الجهاز الهضمي والسكري والضغط", new[] { "طب باطني", "غدد صماء وسكري" }),
        ("الأطفال", "رعاية صحية متكاملة للأطفال وحديثي الولادة", new[] { "طب الأطفال", "أمراض الأطفال الصدرية" }),
        ("النسائية والتوليد", "متابعة الحمل والولادة وأمراض النساء", new[] { "نسائية وتوليد", "علاج العقم" }),
        ("العظام والمفاصل", "علاج الكسور وإصابات الملاعب وأمراض المفاصل", new[] { "جراحة عظام", "علاج طبيعي وإصابات ملاعب" }),
        ("الجلدية والتجميل", "أمراض الجلد والشعر والعلاجات التجميلية", new[] { "أمراض جلدية", "ليزر وتجميل" }),
        ("العيون", "فحص النظر وعلاج أمراض العين", new[] { "طب وجراحة العيون", "شبكية وعدسات" }),
    };

    private static readonly (string First, string Last, string Slug)[] DoctorDefs =
    {
        ("أحمد", "الخطيب", "ahmad.khateeb"), ("ليلى", "حمدان", "layla.hamdan"), ("خالد", "النابلسي", "khaled.nabulsi"),
        ("سارة", "عودة", "sara.odeh"), ("محمود", "شحادة", "mahmoud.shehadeh"), ("رنا", "القاسم", "rana.qassem"),
        ("يوسف", "زيدان", "yousef.zeidan"), ("هدى", "البرغوثي", "huda.barghouthi"), ("عمر", "الجعبري", "omar.jabari"),
        ("دينا", "أبو سعدة", "dina.abusaada"), ("طارق", "عيسى", "tareq.issa"), ("مريم", "الكرمي", "maryam.karmi"),
    };

    // ===================== 1) كتالوج: دوام، أسعار، أقسام =====================
    private async Task CatalogAsync()
    {
        db.shiftSchedules.AddRange(
            new ShiftSchedule { ShiftName = ShiftGroup.A, StartTime = new TimeOnly(7, 0), EndTime = new TimeOnly(15, 0) },
            new ShiftSchedule { ShiftName = ShiftGroup.B, StartTime = new TimeOnly(15, 0), EndTime = new TimeOnly(23, 0) },
            new ShiftSchedule { ShiftName = ShiftGroup.C, StartTime = new TimeOnly(23, 0), EndTime = new TimeOnly(7, 0) });

        ServicePrice Sp(string name, decimal price, ServiceType t) => new() { ServiceName = name, Price = price, Type = t, IsActive = true, CreatedAt = nowUtc.AddDays(-90), UpdatedAt = nowUtc.AddDays(-90) };

        var appt = Sp("كشفية طبية", 60m, ServiceType.Appointment);
        var follow = Sp("مراجعة (متابعة)", 30m, ServiceType.FollowUp);
        var consult = Sp("استشارة طبية عن بعد", 80m, ServiceType.ConsultationCost);
        singlePrices[ServiceType.Appointment] = appt;
        singlePrices[ServiceType.FollowUp] = follow;
        singlePrices[ServiceType.ConsultationCost] = consult;

        labServices = new List<ServicePrice>
        {
            Sp("تحليل دم شامل CBC", 40m, ServiceType.LabTest),
            Sp("سكر صائم", 20m, ServiceType.LabTest),
            Sp("سكر تراكمي HbA1c", 50m, ServiceType.LabTest),
            Sp("صورة دهون كاملة", 60m, ServiceType.LabTest),
            Sp("فيتامين D", 90m, ServiceType.LabTest),
            Sp("وظائف كلى", 45m, ServiceType.LabTest),
            Sp("وظائف غدة درقية TSH", 55m, ServiceType.LabTest),
            Sp("فحص بول عام", 15m, ServiceType.LabTest),
            Sp("وظائف كبد", 50m, ServiceType.LabTest),
        };
        supplies = new List<ServicePrice>
        {
            Sp("حقنة", 15m, ServiceType.MedicalSupply),
            Sp("ضماد طبي", 5m, ServiceType.MedicalSupply),
            Sp("رباط ضاغط", 35m, ServiceType.MedicalSupply),
            Sp("محلول وريدي", 25m, ServiceType.MedicalSupply),
            Sp("طقم قفازات وكمامة", 3m, ServiceType.MedicalSupply),
        };
        var other = Sp("تقرير طبي", 20m, ServiceType.Other);

        db.ServicePrices.AddRange(new[] { appt, follow, consult, other }.Concat(labServices).Concat(supplies));

        var deptImgText = new[] { "Internal+Medicine", "Pediatrics", "Gynecology", "Orthopedics", "Dermatology", "Ophthalmology" };
        depts = DeptDefs.Select((d, i) => new Department
        {
            Name = d.Name,
            Description = d.Desc,
            ImageUrl = $"https://placehold.co/600x400/0D9488/ffffff/png?text={deptImgText[i]}"
        }).ToList();
        db.Departments.AddRange(depts);
        await db.SaveChangesAsync();
    }

    // ===================== 2) الطاقم والدكاترة =====================
    private async Task PeopleAsync()
    {
        var adminDef = c.Index == 1 ? ("رامي", "الصالحي") : ("هبة", "الدجاني");
        admin = MakeUser(adminDef.Item1, adminDef.Item2, $"admin.c{c.Index}@sehatak-demo.com", userRole.Admin);
        admin.phoneNumber = c.Index == 1 ? "0599100001" : "0599200001";

        receptionists = new List<User>
        {
            MakeUser("منى", "حجازي", Email("mona.hijazi"), userRole.Receptionist),
            MakeUser("سليم", "أبو ليل", Email("salim.abulail"), userRole.Receptionist),
        };
        labTechs = new List<User>
        {
            MakeUser("جهاد", "دراغمة", Email("jihad.daraghmeh"), userRole.LabTechnician),
            MakeUser("إسراء", "الطويل", Email("esraa.tawil"), userRole.LabTechnician),
        };
        nurses = new List<User>
        {
            MakeUser("نادين", "سمارة", Email("nadine.samara"), userRole.Nurse),
            MakeUser("بسام", "الحوراني", Email("bassam.hourani"), userRole.Nurse),
        };
        generalDoctor = MakeUser("وليد", "ناصر الدين", Email("walid.nasereddin"), userRole.GeneralDoctor);

        var docUsers = new List<User>();
        for (int i = 0; i < 12; i++)
        {
            var def = DoctorDefs[(i + 4 * (c.Index - 1)) % 12];
            var docUser = MakeUser(def.First, def.Last, Email(def.Slug), userRole.Doctor);
            var isFemale = def.First is "ليلى" or "سارة" or "رنا" or "هدى" or "دينا" or "مريم";
            docUser.ProfileImageUrl = $"https://randomuser.me/api/portraits/{(isFemale ? "women" : "men")}/{10 + i * 3 + c.Index}.jpg";
            docUsers.Add(docUser);
        }
        GiveStaffPhotos(new[] { admin }.Concat(receptionists).Concat(labTechs).Concat(nurses).Append(generalDoctor));
        db.Users.Add(admin);
        db.Users.AddRange(receptionists);
        db.Users.AddRange(labTechs);
        db.Users.AddRange(nurses);
        db.Users.Add(generalDoctor);
        db.Users.AddRange(docUsers);
        await db.SaveChangesAsync();

        for (int i = 0; i < 12; i++)
        {
            var deptIdx = i / 2;
            var spec = DeptDefs[deptIdx].Specs[i % 2];
            var u = docUsers[i];
            var doc = new Doctor
            {
                userId = u.Id,
                departmentId = depts[deptIdx].Id,
                Specialization = spec,
                Bio = $"د. {u.firstName} {u.lastName}، {spec}، خبرة أكثر من {8 + i} سنوات في المجال.",
                OnlineEnabled = i % 2 == 0
            };
            db.Doctors.Add(doc);
            doctors.Add((u, doc, deptIdx));
        }
        await db.SaveChangesAsync();
    }

    // ===================== 3) جداول الدكاترة والدوام والحضور =====================
    private async Task SchedulesAsync()
    {
        // جدول الدكتور: الأحد-الخميس 09:00-15:00 بفترات 20 دقيقة
        var days = new[] { DayOfWeek.Sunday, DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday };
        foreach (var d in doctors)
        {
            foreach (var day in days)
            {
                db.DoctorSchedules.Add(new Doctorschedule
                {
                    DoctorId = d.Doc.Id,
                    DayOfWeek = day,
                    StartTime = new TimeOnly(9, 0),
                    EndTime = new TimeOnly(15, 0),
                    IsActive = true,
                    SlotDurationMinutes = 20
                });
            }
        }

        // أيام حظر (إجازات) لـ 4 دكاترة
        for (int i = 0; i < 4; i++)
        {
            var doc = doctors[i * 3].Doc;
            var d = NextWorkDay(today.AddDays(5 + i * 2));
            db.DoctorBlockedDays.Add(new DoctorBlockedDay { doctorId = doc.Id, date = d, timeSlot = null, isBlocked = true, Reason = "إجازة سنوية" });
        }
        var slotDoc = doctors[1].Doc;
        var slotDay = NextWorkDay(today.AddDays(3));
        db.DoctorBlockedDays.Add(new DoctorBlockedDay { doctorId = slotDoc.Id, date = slotDay, timeSlot = new TimeOnly(10, 0), isBlocked = true, Reason = "اجتماع إداري" });
        db.DoctorBlockedDays.Add(new DoctorBlockedDay { doctorId = slotDoc.Id, date = slotDay, timeSlot = new TimeOnly(10, 20), isBlocked = true, Reason = "اجتماع إداري" });
        await db.SaveChangesAsync();

        // دوام الطاقم: -14 .. +14 يوم (بدون الجمعة)
        var staff = receptionists.Concat(labTechs).Concat(nurses).Append(generalDoctor).ToList();
        var shiftsByKey = new Dictionary<(int, DateOnly), StaffShift>();
        for (int k = 0; k < staff.Count; k++)
        {
            var group = (ShiftGroup)(k % 3 + 1);
            for (int off = -14; off <= 14; off++)
            {
                var date = today.AddDays(off);
                if (date.DayOfWeek == DayOfWeek.Friday) continue;
                var sh = new StaffShift { UserId = staff[k].Id, ShiftDate = date, ShiftName = group, IsActive = true };
                db.StaffShifts.Add(sh);
                shiftsByKey[(staff[k].Id, date)] = sh;
            }
        }
        await db.SaveChangesAsync();

        // الحضور للأيام الماضية واليوم
        foreach (var kv in shiftsByKey.Where(x => x.Key.Item2 <= today))
        {
            var (userId, date) = kv.Key;
            var sh = kv.Value;
            var (start, end) = sh.ShiftName switch
            {
                ShiftGroup.A => (new TimeOnly(7, 0), new TimeOnly(15, 0)),
                ShiftGroup.B => (new TimeOnly(15, 0), new TimeOnly(23, 0)),
                _ => (new TimeOnly(23, 0), new TimeOnly(7, 0)),
            };
            var startDt = date.ToDateTime(start);
            var endDt = sh.ShiftName == ShiftGroup.C ? date.AddDays(1).ToDateTime(end) : date.ToDateTime(end);

            var att = new StaffAttendance { UserId = userId, StaffShiftId = sh.Id, AttendanceDate = date };
            var r = rnd.NextDouble();
            if (date == today)
            {
                if (nowLocal >= startDt)
                {
                    att.attendanceStatus = AttendanceStatus.Present;
                    att.CheckInTime = startDt.AddMinutes(rnd.Next(-5, 6));
                }
                else continue;
            }
            else if (r < 0.80) { att.attendanceStatus = AttendanceStatus.Present; att.CheckInTime = startDt.AddMinutes(rnd.Next(-8, 5)); att.CheckOutTime = endDt.AddMinutes(rnd.Next(0, 15)); }
            else if (r < 0.88) { att.attendanceStatus = AttendanceStatus.Late; att.CheckInTime = startDt.AddMinutes(rnd.Next(20, 45)); att.CheckOutTime = endDt.AddMinutes(rnd.Next(0, 15)); }
            else if (r < 0.92) { att.attendanceStatus = AttendanceStatus.EarlyOut; att.CheckInTime = startDt.AddMinutes(rnd.Next(-5, 5)); att.CheckOutTime = endDt.AddMinutes(-rnd.Next(45, 120)); }
            else if (r < 0.96) { att.attendanceStatus = AttendanceStatus.OnLeave; }
            else { att.attendanceStatus = AttendanceStatus.Absent; }
            db.StaffAttendances.Add(att);
        }
        await db.SaveChangesAsync();
    }

    private static DateOnly NextWorkDay(DateOnly d)
    {
        while (d.DayOfWeek == DayOfWeek.Friday || d.DayOfWeek == DayOfWeek.Saturday) d = d.AddDays(1);
        return d;
    }

    // ===================== 4) المرضى =====================
    private async Task PatientsAsync()
    {
        for (int k = 0; k < 40; k++)
        {
            var male = k % 2 == 0;
            var first = male ? MaleFirst[(k / 2) % MaleFirst.Length] : FemaleFirst[(k / 2) % FemaleFirst.Length];
            var last = LastNames[(k * 7) % LastNames.Length];
            var u = MakeUser(first, last, $"patient{k + 1:00}@sehatak-demo.com", userRole.Patient);
            u.phoneNumber = NextPhone("0569");
            u.ProfileImageUrl = $"https://randomuser.me/api/portraits/{(male ? "men" : "women")}/{50 + k}.jpg";
            patientUsers.Add(u);
        }
        db.Users.AddRange(patientUsers);
        await db.SaveChangesAsync();

        var bloodTypes = Enum.GetValues<BloodType>();
        for (int k = 0; k < patientUsers.Count; k++)
        {
            var u = patientUsers[k];
            var p = new Patient
            {
                userId = u.Id,
                DateOfBith = today.AddYears(-(18 + rnd.Next(0, 55))).AddDays(-rnd.Next(0, 300)),
                NotifiableUserId = u.Id,
                WhatsappNumber = u.phoneNumber!,
                BloodType = bloodTypes[rnd.Next(bloodTypes.Length)],
                Gender = k % 2 == 0 ? Gender.Male : Gender.Female
            };
            patients.Add(p);
        }
        db.Patients.AddRange(patients);
        await db.SaveChangesAsync();

        // أبناء (مرضى فرعيين) لأول 6 مرضى
        for (int k = 0; k < 6; k++)
        {
            var parent = patients[k];
            var pu = patientUsers[k];
            var male = k % 2 == 1;
            subPatients.Add(new Patient
            {
                userId = null,
                ParentPatientId = parent.patientId,
                FirstName = male ? MaleFirst[(k + 5) % MaleFirst.Length] : FemaleFirst[(k + 5) % FemaleFirst.Length],
                LastName = pu.lastName,
                DateOfBith = today.AddYears(-(2 + rnd.Next(0, 10))).AddDays(-rnd.Next(0, 300)),
                NotifiableUserId = pu.Id,
                WhatsappNumber = pu.phoneNumber!,
                BloodType = parent.BloodType,
                Gender = male ? Gender.Male : Gender.Female
            });
        }
        db.Patients.AddRange(subPatients);
        await db.SaveChangesAsync();
    }
}
