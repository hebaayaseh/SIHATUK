using Sehatak.Domain.Entities;
using Sehatak.Domain.Entities.TenantEntities;
using Sehatak.Domain.Enums;
using Sehatak.Domain.Enums.PaymentEnums;
using Sehatak.Domain.Enums.PostponeEnums;

namespace Sehatak.API.Seeding;

internal sealed partial class TenantSeeder
{
    // نصوص طبية حسب القسم (التشخيص، الوصفة، الملاحظات)
    private static readonly (string[] Diag, string[] Rx, string[] Notes)[] Medical =
    {
        (new[] { "التهاب معدة حاد", "ارتفاع ضغط الدم الشرياني", "سكري النوع الثاني غير منتظم" },
         new[] { "أوميبرازول 20 ملغ مرة يوميًا قبل الفطور لمدة أسبوعين", "أملوديبين 5 ملغ صباحًا", "ميتفورمين 500 ملغ مرتين يوميًا مع الطعام" },
         new[] { "تجنب الأطعمة الحارة والدسمة وإعادة الفحص بعد أسبوعين", "قياس الضغط يوميًا وتقليل الملح", "فحص السكر التراكمي بعد 3 أشهر" }),
        (new[] { "التهاب حلق فيروسي", "التهاب أذن وسطى", "نزلة معوية خفيفة" },
         new[] { "باراسيتامول شراب حسب الوزن عند الحرارة", "أموكسيسيلين شراب 5 أيام", "محلول معالجة الجفاف بعد كل إسهال" },
         new[] { "الراحة وشرب السوائل بكثرة", "متابعة بعد 5 أيام إذا استمرت الحرارة", "الاستمرار بالرضاعة والأكل الخفيف" }),
        (new[] { "متابعة حمل - الأسبوع 24", "التهاب مهبلي فطري", "اضطراب في الدورة الشهرية" },
         new[] { "حمض الفوليك وفيتامينات الحمل يوميًا", "كريم مضاد فطري لمدة 7 أيام", "فحص هرمونات وسونار حوض" },
         new[] { "موعد المتابعة بعد 4 أسابيع", "تجنب الغسولات الكيميائية", "إعادة التقييم بعد الدورة القادمة" }),
        (new[] { "التواء في الكاحل", "آلام أسفل الظهر الميكانيكية", "التهاب أوتار الكتف" },
         new[] { "كمادات باردة ومسكن عند الحاجة مع رباط ضاغط", "ديكلوفيناك جل موضعي وجلسات علاج طبيعي", "إيبوبروفين 400 ملغ بعد الأكل 5 أيام" },
         new[] { "الراحة وتجنب الحمل الثقيل 10 أيام", "تمارين تقوية العضلات الأساسية", "أشعة للكتف إذا لم يتحسن خلال أسبوعين" }),
        (new[] { "حب شباب التهابي", "التهاب جلد تحسسي", "فطريات الأظافر" },
         new[] { "كريم موضعي مع غسول مناسب للبشرة", "كريم كورتيزون خفيف 7 أيام", "دهان مضاد فطري لمدة 3 أشهر" },
         new[] { "استخدام واقي شمس يوميًا", "تجنب المواد المسببة للحساسية", "المتابعة بعد 6 أسابيع" }),
        (new[] { "ضعف نظر بسيط (قِصر نظر)", "التهاب ملتحمة", "جفاف عين" },
         new[] { "نظارة طبية جديدة حسب القياس", "قطرة مضاد حيوي 5 أيام", "دموع صناعية 4 مرات يوميًا" },
         new[] { "فحص النظر سنويًا", "تجنب فرك العين وغسل اليدين", "تقليل وقت الشاشات والراحة كل 20 دقيقة" }),
    };

    private static readonly string[] Reviews =
    {
        "دكتور ممتاز ومتعاون، شرح الحالة بالتفصيل.", "التعامل راقي والموعد كان بوقته.", "تجربة جيدة جدًا وأنصح فيه.",
        "الانتظار كان قصير والفحص دقيق.", "شكرًا دكتور، تحسنت حالتي بسرعة.", "ممتاز، بس تمنيت وقت أطول بالكشف.",
        "طبيب محترف وصبور مع الأطفال.", "خدمة ممتازة والمركز نظيف ومرتب.",
    };

    private static readonly string[] CancelReasons = { "تعذّر الحضور بسبب ظرف طارئ", "تغيّرت الظروف", "حجز مكرر", "تحسّنت الحالة" };

    private PaymentMethod RandMethod()
    {
        var r = rnd.NextDouble();
        return r < 0.6 ? PaymentMethod.cash : r < 0.9 ? PaymentMethod.card : PaymentMethod.online;
    }

    // ===================== 5) المواعيد (≈150) =====================
    private async Task AppointmentsAsync()
    {
        var allPatients = patients.Concat(subPatients).ToList();
        var apptPrice = singlePrices[ServiceType.Appointment].Price;
        var used = new HashSet<(int, DateOnly, TimeOnly)>();
        var queueCounter = new Dictionary<(int, DateOnly), int>();
        var nowT = TimeOnly.FromDateTime(nowLocal);

        int PickOffset()
        {
            var r = rnd.NextDouble();
            if (r < 0.70) return -rnd.Next(1, 46);   // ماضي
            if (r < 0.80) return 0;                   // اليوم
            return rnd.Next(1, 15);                   // قادم
        }

        for (int i = 0; i < 150; i++)
        {
            var off = PickOffset();
            var date = today.AddDays(off);
            while (date.DayOfWeek == DayOfWeek.Friday || date.DayOfWeek == DayOfWeek.Saturday)
                date = date.AddDays(off < 0 ? -1 : 1);
            off = date.DayNumber - today.DayNumber;

            var d = Pick(doctors);
            var patient = Pick(allPatients);

            TimeOnly? slot = null;
            int? queue = null;
            TimeOnly statusSlot;

            if (!c.QueueMode)
            {
                for (int t = 0; t < 40 && slot == null; t++)
                {
                    var s = new TimeOnly(9, 0).AddMinutes(20 * rnd.Next(18));
                    if (used.Add((d.Doc.Id, date, s))) slot = s;
                }
                if (slot == null) continue;
                statusSlot = slot.Value;
            }
            else
            {
                var key = (d.Doc.Id, date);
                queueCounter.TryGetValue(key, out var n);
                n++;
                if (n > 18) continue;
                queueCounter[key] = n;
                queue = n;
                statusSlot = new TimeOnly(9, 0).AddMinutes(20 * (n - 1));
            }

            // الحالة
            AppointmentStatus status;
            var r = rnd.NextDouble();
            if (off < 0)
                status = r < 0.78 ? AppointmentStatus.Completed : r < 0.88 ? AppointmentStatus.Cancelled : r < 0.95 ? AppointmentStatus.NoShow : AppointmentStatus.Rescheduled;
            else if (off == 0)
                status = statusSlot < nowT.AddMinutes(-40) ? AppointmentStatus.Completed
                       : statusSlot < nowT.AddMinutes(-10) ? AppointmentStatus.InProgress
                       : statusSlot < nowT.AddMinutes(10) ? AppointmentStatus.CheckedIn
                       : r < 0.7 ? AppointmentStatus.Confirmed : AppointmentStatus.Pending;
            else
                status = r < 0.70 ? AppointmentStatus.Confirmed : r < 0.95 ? AppointmentStatus.Pending : AppointmentStatus.Cancelled;

            var dt = date.ToDateTime(statusSlot);
            var receptionist = Pick(receptionists);
            var created = off < 0 ? dt.AddDays(-rnd.Next(1, 6)) : nowUtc.AddDays(-rnd.Next(0, 4));
            if (created > nowUtc) created = nowUtc.AddHours(-1);

            var appt = new Appointment
            {
                ReceptionistId = receptionist.Id,
                patientId = patient.patientId,
                doctorId = d.Doc.Id,
                appointmentDate = date,
                timeSlot = slot,
                queueNumber = queue,
                appointmentStatus = status,
                prepayment = c.Prepay ? c.PrepayAmount : 0m,
                ConsultationCost = apptPrice,
                createdAt = created,
                updateAt = created,
                ReminderSent = off < 0,
                RescheduleCount = status == AppointmentStatus.Rescheduled ? 1 : 0,
            };

            if (status == AppointmentStatus.Cancelled)
            {
                appt.cancellationReason = Pick(CancelReasons);
                appt.updateAt = created.AddHours(2);
            }

            if (status is AppointmentStatus.CheckedIn or AppointmentStatus.InProgress or AppointmentStatus.Completed)
            {
                appt.CheckInTime = dt.AddMinutes(-rnd.Next(3, 15));
                if (status is AppointmentStatus.InProgress or AppointmentStatus.Completed)
                    appt.actualStartTime = dt.AddMinutes(rnd.Next(0, 10));
                if (status == AppointmentStatus.Completed)
                {
                    appt.actualEndTime = appt.actualStartTime!.Value.AddMinutes(rnd.Next(12, 30));
                    appt.CheckOutTime = appt.actualEndTime.Value.AddMinutes(rnd.Next(2, 8));
                }
            }

            // الدفع حسب الحالة
            var staffId = receptionist.Id;
            if (status == AppointmentStatus.Completed)
            {
                if (rnd.NextDouble() < 0.35)
                {
                    foreach (var sup in supplies.OrderBy(_ => rnd.Next()).Take(rnd.Next(1, 3)))
                    {
                        var qty = rnd.Next(1, 3);
                        appt.Items.Add(new AppointmentItem { ServicePriceId = sup.Id, Quantity = qty, UnitPrice = sup.Price, TotalPrice = sup.Price * qty });
                    }
                    appt.ItemsTotal = appt.Items.Sum(x => x.TotalPrice);
                }
                appt.BillAmount = appt.ConsultationCost + appt.ItemsTotal;
                appt.Payment = new Payment
                {
                    PatientId = patient.patientId,
                    Amount = appt.BillAmount.Value,
                    Method = RandMethod(),
                    Type = PaymentType.Appointment,
                    Status = PaymentStatus.Paid,
                    PaidAt = appt.CheckOutTime ?? dt,
                    RecordedByStaffId = staffId,
                    Notes = c.Prepay ? "شامل الدفعة المقدمة" : null
                };

                // سجل طبي
                var m = Medical[d.Dept];
                var ix = rnd.Next(3);
                appt.MedicalRecord = new MedicalRecord
                {
                    PatientId = patient.patientId,
                    DoctorId = d.Doc.Id,
                    Diagnosis = m.Diag[ix],
                    Prescription = m.Rx[ix],
                    Notes = m.Notes[ix],
                    CreatedAt = appt.actualEndTime ?? dt,
                    UpdatedAt = appt.actualEndTime ?? dt
                };

                // تقييم
                if (off < -2 && rnd.NextDouble() < 0.55)
                {
                    appt.Rating = new DoctorRating
                    {
                        DoctorId = d.Doc.Id,
                        PatientId = patient.patientId,
                        Rating = rnd.NextDouble() < 0.7 ? 5 : rnd.Next(3, 5),
                        Review = Pick(Reviews),
                        CreatedAt = dt.AddDays(1),
                        UpdateAt = dt.AddDays(1)
                    };
                }
            }
            else if (c.Prepay && status is AppointmentStatus.Pending or AppointmentStatus.Confirmed or AppointmentStatus.CheckedIn or AppointmentStatus.InProgress or AppointmentStatus.NoShow)
            {
                appt.Payment = new Payment
                {
                    PatientId = patient.patientId,
                    Amount = c.PrepayAmount,
                    Method = PaymentMethod.online,
                    Type = PaymentType.Prepayment,
                    Status = PaymentStatus.Paid,
                    PaidAt = created,
                    ReferenceNumber = $"PRE-{rnd.Next(100000, 999999)}",
                    Notes = "دفعة مقدمة عند الحجز"
                };
            }
            else if (c.Prepay && status == AppointmentStatus.Cancelled)
            {
                appt.Payment = new Payment
                {
                    PatientId = patient.patientId,
                    Amount = c.PrepayAmount / 2,
                    Method = PaymentMethod.online,
                    Type = PaymentType.Refund,
                    Status = PaymentStatus.Refunded,
                    PaidAt = appt.updateAt,
                    ReferenceNumber = $"REF-{rnd.Next(100000, 999999)}",
                    Notes = "استرداد جزئي حسب سياسة المركز"
                };
            }

            appointments.Add(appt);
        }

        db.Appointments.AddRange(appointments);
        await db.SaveChangesAsync();
    }

    // ===================== 6) متابعات، تأجيل، قائمة انتظار =====================
    private async Task AppointmentExtrasAsync()
    {
        var used = new HashSet<(int, DateOnly, TimeOnly)>(
            appointments.Where(a => a.timeSlot != null).Select(a => (a.doctorId, a.appointmentDate, a.timeSlot!.Value)));
        var followPrice = singlePrices[ServiceType.FollowUp].Price;

        var oldCompleted = appointments
            .Where(a => a.appointmentStatus == AppointmentStatus.Completed && a.appointmentDate < today.AddDays(-8) && !a.IsFollowUp)
            .OrderBy(_ => rnd.Next()).Take(8).ToList();

        for (int i = 0; i < oldCompleted.Count; i++)
        {
            var o = oldCompleted[i];
            var fu = new FollowUp
            {
                OriginalAppointmentId = o.Id,
                PatientId = o.patientId,
                DoctorId = o.doctorId,
                ReceptionistId = o.ReceptionistId,
                AllowFollowUpDate = o.appointmentDate.AddDays(14),
                CreatedAt = nowUtc.AddDays(-7),
                UpdatedAt = nowUtc.AddDays(-7),
                Status = FollowUpStatus.Pending
            };

            if (i < 3)
            {
                // متابعة محجوزة بموعد قادم
                var date = NextWorkDay(today.AddDays(2 + i));
                TimeOnly? slot = null;
                int? queue = null;
                if (!c.QueueMode)
                {
                    for (int t = 0; t < 40 && slot == null; t++)
                    {
                        var s = new TimeOnly(9, 0).AddMinutes(20 * rnd.Next(18));
                        if (used.Add((o.doctorId, date, s))) slot = s;
                    }
                    if (slot == null) continue;
                }
                else queue = 19 + i;

                var follow = new Appointment
                {
                    ReceptionistId = o.ReceptionistId,
                    patientId = o.patientId,
                    doctorId = o.doctorId,
                    appointmentDate = date,
                    timeSlot = slot,
                    queueNumber = queue,
                    appointmentStatus = AppointmentStatus.Confirmed,
                    IsFollowUp = true,
                    ConsultationCost = followPrice,
                    createdAt = nowUtc.AddDays(-1),
                    updateAt = nowUtc.AddDays(-1)
                };
                fu.ScheduledAppointment = follow;
                fu.Status = FollowUpStatus.Booked;
                db.Appointments.Add(follow);
            }
            else if (i == 3) fu.Status = FollowUpStatus.Cancelled;

            db.FollowUps.Add(fu);
        }
        await db.SaveChangesAsync();

        // تأجيل: 3 مواعيد قادمة
        var future = appointments
            .Where(a => a.appointmentDate > today.AddDays(1) && a.appointmentStatus == AppointmentStatus.Confirmed)
            .OrderBy(_ => rnd.Next()).Take(3).ToList();
        foreach (var a in future)
        {
            a.appointmentStatus = AppointmentStatus.Postponed;
            a.updateAt = nowUtc;
            db.PostponedServices.Add(new PostponedService
            {
                PatientId = a.patientId,
                CreatedByUserId = a.ReceptionistId ?? receptionists[0].Id,
                Type = PostponeType.DoctorAppointment,
                AppointmentId = a.Id,
                Reason = "تأجيل بسبب ظرف طارئ للطبيب",
                NewDate = NextWorkDay(a.appointmentDate.AddDays(3)),
                Status = PostponeStatus.Active,
                CreatedAt = nowUtc.AddHours(-3)
            });
        }

        // قائمة الانتظار
        var allPatients = patients.Concat(subPatients).ToList();
        for (int i = 0; i < 8; i++)
        {
            db.Waitlists.Add(new Waitlist
            {
                PatientId = Pick(allPatients).patientId,
                DoctorId = Pick(doctors).Doc.Id,
                ReceptionistId = Pick(receptionists).Id,
                PreferredDate = NextWorkDay(today.AddDays(1 + i % 5)),
                Status = i < 5 ? WaitlistStatus.Waiting : i == 5 ? WaitlistStatus.Cancelled : i == 6 ? WaitlistStatus.Exited : WaitlistStatus.Entered,
                CreatedAt = nowUtc.AddDays(-rnd.Next(0, 4))
            });
        }
        await db.SaveChangesAsync();
    }

    // ===================== 7) الاستشارات عن بعد =====================
    private async Task ConsultationsAsync()
    {
        var onlineDocs = doctors.Where(x => x.Doc.OnlineEnabled).ToList();
        var consultPrice = singlePrices[ServiceType.ConsultationCost].Price;
        var statuses = new[]
        {
            ConsultationStatus.Completed, ConsultationStatus.Completed, ConsultationStatus.Completed, ConsultationStatus.Completed,
            ConsultationStatus.Accepted, ConsultationStatus.Accepted, ConsultationStatus.Accepted,
            ConsultationStatus.Pending, ConsultationStatus.Pending, ConsultationStatus.Pending,
            ConsultationStatus.Rejected, ConsultationStatus.Cancelled,
        };
        var notes = new[] { "استشارة بخصوص نتائج التحاليل", "متابعة حالة مزمنة", "استفسار عن الأدوية الموصوفة", "رأي ثاني بخصوص التشخيص", "استشارة قبل السفر" };

        for (int i = 0; i < statuses.Length; i++)
        {
            var st = statuses[i];
            var d = onlineDocs[i % onlineDocs.Count];
            var p = patients[(i * 3) % patients.Count];
            DateTime sched = st switch
            {
                ConsultationStatus.Completed => nowLocal.Date.AddDays(-rnd.Next(2, 20)).AddHours(10 + rnd.Next(0, 5)),
                ConsultationStatus.Accepted => nowLocal.Date.AddDays(rnd.Next(1, 6)).AddHours(11 + rnd.Next(0, 4)),
                ConsultationStatus.Pending => nowLocal.Date.AddDays(rnd.Next(2, 8)).AddHours(12),
                _ => nowLocal.Date.AddDays(-rnd.Next(1, 5)).AddHours(13)
            };

            var cons = new Consultation
            {
                PatientId = p.patientId,
                DoctorId = d.Doc.Id,
                ScheduledAt = sched,
                Status = st,
                VideoLink = st is ConsultationStatus.Accepted or ConsultationStatus.Completed ? $"https://meet.jit.si/sehatak-c{c.Index}-{1000 + i}" : null,
                Notes = notes[i % notes.Length]
            };

            var payStatus = st switch
            {
                ConsultationStatus.Pending => PaymentStatus.Pending,
                ConsultationStatus.Rejected or ConsultationStatus.Cancelled => PaymentStatus.Refunded,
                _ => PaymentStatus.Paid
            };
            cons.Payment = new Payment
            {
                PatientId = p.patientId,
                Amount = consultPrice,
                Method = PaymentMethod.online,
                Type = PaymentType.Consultation,
                Status = payStatus,
                PaidAt = sched.AddDays(-1),
                ReferenceNumber = $"CON-{rnd.Next(100000, 999999)}",
                ExpiresAt = st == ConsultationStatus.Pending ? nowUtc.AddHours(12) : null
            };
            db.Consultations.Add(cons);

            if (st == ConsultationStatus.Completed)
            {
                var m = Medical[d.Dept];
                var ix = rnd.Next(3);
                db.MedicalRecords.Add(new MedicalRecord
                {
                    PatientId = p.patientId,
                    DoctorId = d.Doc.Id,
                    Consultation = cons,
                    Diagnosis = m.Diag[ix],
                    Prescription = m.Rx[ix],
                    Notes = "استشارة عن بعد - " + m.Notes[ix],
                    CreatedAt = sched.AddMinutes(30),
                    UpdatedAt = sched.AddMinutes(30)
                });
            }
        }
        await db.SaveChangesAsync();
    }

    // ===================== 8) المختبر =====================
    private async Task LabAsync()
    {
        var completedAppts = appointments.Where(a => a.appointmentStatus == AppointmentStatus.Completed).ToList();
        // قيم نتائج منطقية لكل تحليل (بنفس ترتيب labServices)
        var ranges = new (double Min, double Max)[] { (11, 16), (80, 130), (4.8, 8.5), (140, 260), (14, 45), (0.6, 1.3), (0.8, 5.5), (0, 0), (15, 55) };
        var aiTexts = new[]
        {
            "النتائج ضمن الحدود الطبيعية بشكل عام. ينصح بالمتابعة الدورية.",
            "لوحظ ارتفاع طفيف في بعض القيم. ينصح بمراجعة الطبيب وتعديل النمط الغذائي.",
            "القيم قريبة من الحد الأعلى الطبيعي. يفضل إعادة الفحص بعد شهر.",
            "تم رصد انخفاض في بعض المؤشرات. ينصح بتناول المكملات بعد استشارة الطبيب.",
        };

        var statuses = new[]
        {
            LabRequestStatus.Completed, LabRequestStatus.Completed, LabRequestStatus.Completed, LabRequestStatus.Completed,
            LabRequestStatus.Completed, LabRequestStatus.Completed, LabRequestStatus.Completed, LabRequestStatus.Completed,
            LabRequestStatus.Processing, LabRequestStatus.Processing, LabRequestStatus.Processing,
            LabRequestStatus.Collected, LabRequestStatus.Collected, LabRequestStatus.Collected,
            LabRequestStatus.Pending, LabRequestStatus.Pending, LabRequestStatus.Pending, LabRequestStatus.Pending,
            LabRequestStatus.Cancelled, LabRequestStatus.Cancelled,
        };

        for (int i = 0; i < statuses.Length; i++)
        {
            var st = statuses[i];
            var appt = Pick(completedAppts);
            var doc = doctors.First(x => x.Doc.Id == appt.doctorId);
            var requestedAt = nowUtc.AddDays(-(st == LabRequestStatus.Completed ? rnd.Next(3, 30) : rnd.Next(0, 3))).AddHours(-rnd.Next(0, 6));

            var req = new LabRequest
            {
                DoctorId = appt.doctorId,
                PatientId = appt.patientId,
                RequestedByUserId = doc.User.Id,
                AppointmentId = appt.Id,
                Notes = i % 3 == 0 ? "صيام 8 ساعات قبل الفحص" : null,
                Status = st,
                RequstedAt = requestedAt,
                UpdatedAt = requestedAt.AddHours(2)
            };
            db.LabRequests.Add(req);
            await db.SaveChangesAsync();

            var tests = labServices.OrderBy(_ => rnd.Next()).Take(rnd.Next(1, 4)).ToList();
            foreach (var t in tests)
            {
                var idx = labServices.IndexOf(t);
                decimal? value = null;
                if (st == LabRequestStatus.Completed && ranges[idx].Max > 0)
                    value = Math.Round((decimal)(ranges[idx].Min + rnd.NextDouble() * (ranges[idx].Max - ranges[idx].Min)), 1);
                db.LabRequestItems.Add(new LabRequestItem
                {
                    LabRequestId = req.Id,
                    ServicePriceId = t.Id,
                    UnitPrice = t.Price,
                    ResultValue = value,
                    IsAvailable = true
                });
            }
            await db.SaveChangesAsync();

            if (st == LabRequestStatus.Cancelled) continue;

            var total = tests.Sum(t => t.Price);
            var payment = new Payment
            {
                PatientId = appt.patientId,
                Amount = total,
                Method = RandMethod(),
                Type = PaymentType.Lab,
                Status = st == LabRequestStatus.Pending ? PaymentStatus.Pending : PaymentStatus.Paid,
                PaidAt = requestedAt.AddHours(1),
                RecordedByStaffId = Pick(receptionists).Id,
                LabRequestId = req.Id
            };
            db.Payments.Add(payment);
            await db.SaveChangesAsync();

            if (st is LabRequestStatus.Completed or LabRequestStatus.Processing)
            {
                db.LabResults.Add(new LabResult
                {
                    PatientId = appt.patientId,
                    TechnicianId = Pick(labTechs).Id,
                    LabRequestId = req.Id,
                    PaymentId = payment.Id,
                    Status = st == LabRequestStatus.Completed ? (i % 2 == 0 ? LabStatus.Delivered : LabStatus.Completed) : LabStatus.Checked,
                    AiSummary = st == LabRequestStatus.Completed ? Pick(aiTexts) : null,
                    CreatedAt = requestedAt.AddHours(5)
                });
            }
        }
        await db.SaveChangesAsync();
    }
}
