using Microsoft.EntityFrameworkCore;
using Sehatak.Application.Common;
using Sehatak.Application.DTOs.AppointmentDto;
using Sehatak.Application.DTOs.Exceptions;
using Sehatak.Application.DTOs.GetStaffDto;
using Sehatak.Application.Interfaces.ApointmentInterface;
using Sehatak.Application.Interfaces.AuditLog;
using Sehatak.Domain.Entities.TenantEntities;
using Sehatak.Domain.Enums;
using Sehatak.Domain.Enums.PostponeEnums;
using Sehatak.Domain.Enums.SharedEnums;
using Sehatak.Infrastructure.CalculateSlot;
using Sehatak.Infrastructure.Data;

namespace Sehatak.Infrastructure.Services.AppointmentService
{
    public partial class appointmentService : IAppointment
    {
        private readonly SharedDbContext sharedDbContext;
        private readonly TenantDbContextFactory contextFactory;
        private readonly GenerateTheoreticalSlots generateTheoreticalSlots;
        private readonly IAuditLog auditLog;
        public appointmentService(SharedDbContext sharedDbContext, TenantDbContextFactory contextFactory, GenerateTheoreticalSlots generateTheoreticalSlot, IAuditLog auditLog)
        {
            this.sharedDbContext = sharedDbContext;
            this.contextFactory = contextFactory;
            this.generateTheoreticalSlots = generateTheoreticalSlot;
            this.auditLog = auditLog;
        }

        public async Task<AvailableDoctorSlot> GetAvailableDoctorSlot(int centerId, int doctorId, DateOnly date)
        {
            var today = ClinicClock.Today;
            if (date < today)

                throw new BusinessException("Date.Invalid");

            var center = await sharedDbContext.MedicalCenters
               .FirstOrDefaultAsync(c => c.Id == centerId && c.CenterStatus == CenterStatus.Active);

            if (center == null)
                throw new BusinessException("Center.NotFound");


            using var db = contextFactory.CreateForCenter(centerId);

            var doctor = await db.Doctors
                .Include(u => u.user)
                .FirstOrDefaultAsync(d => d.Id == doctorId
                                     && d.user.isActive);

            if (doctor == null)
                throw new BusinessException("Doctor.NotFound");


            var isDayBlocked = await db.DoctorBlockedDays
                 .Where(bd => bd.doctorId == doctorId
                        && bd.isBlocked
                        && bd.date == date
                        && bd.timeSlot.HasValue)
                 .Select(bd => bd.timeSlot!.Value)
                 .ToListAsync();


            var schedule = await db.DoctorSchedules
                .Include(d => d.doctor)
                .Where(d => d.DoctorId == doctorId
                       && d.IsActive
                       && d.DayOfWeek == date.DayOfWeek)
                .FirstOrDefaultAsync();

            if (schedule == null)
                throw new BusinessException("Schedule.NotFound");

            var theoreticalSlots = generateTheoreticalSlots.GenerateTheoreticalSlot(
                schedule.StartTime, schedule.EndTime,
                schedule.SlotDurationMinutes ?? throw new BusinessException("Schedule.SlotDurationMissing"));

            var bookedSlots = await db.Appointments
                .Where(a => a.doctorId == doctorId
                       && (a.appointmentStatus == AppointmentStatus.Pending
                            || a.appointmentStatus == AppointmentStatus.Confirmed
                            || a.appointmentStatus == AppointmentStatus.CheckedIn
                            || a.appointmentStatus == AppointmentStatus.InProgress
                            || a.appointmentStatus == AppointmentStatus.Completed)
                       && a.appointmentDate == date)
                       .Select(a => a.timeSlot)
                       .ToListAsync();

            var isWholeDayBlocked = await db.DoctorBlockedDays
                .AnyAsync(bd => bd.doctorId == doctorId && bd.isBlocked && bd.date == date && bd.timeSlot == null);
            var availableSlots = isWholeDayBlocked
                ? new List<TimeOnly>()
               : theoreticalSlots
               .Where(slot => slot.HasValue)
               .Select(slot => slot!.Value)
               .Except(bookedSlots.Where(b => b.HasValue).Select(b => b!.Value))
               .Except(isDayBlocked)
               .OrderBy(s => s)
               .ToList();

            if (date == today)
            {
                var nowTime = TimeOnly.FromDateTime(ClinicClock.Now);
                availableSlots = availableSlots.Where(slot => slot > nowTime).ToList();
            }

            availableSlots = availableSlots.OrderBy(s => s).ToList();

            return new AvailableDoctorSlot
            {
                doctorId = doctorId,
                doctorName = $"{doctor.user.firstName} {doctor.user.lastName}",
                DayOfWeek = schedule.DayOfWeek,
                date = date,
                dateAvailable = availableSlots
            };

        }
        public async Task<BookAppointmentRespesponse> BookAppointmentAsync(int centerId, int doctorId, int userId, BookAppointmentRequest request)
        {

            var today = ClinicClock.Today;
            if (request.dateOnly < today)
                throw new BusinessException("Date.Invalid");

            var center = await sharedDbContext.MedicalCenters
                .FirstOrDefaultAsync(c => c.Id == centerId
                                     && c.CenterStatus == CenterStatus.Active);

            if (center == null)
                throw new BusinessException("Center.NotFound");

            using var db = contextFactory.CreateForCenter(centerId);

            var doctor = await db.Doctors
               .Include(u => u.user)
               .FirstOrDefaultAsync(d => d.Id == doctorId
                                    && d.user.isActive);

            if (doctor == null)
                throw new BusinessException("Doctor.NotFound");

            var isDayBlocked = await db.DoctorBlockedDays
                .Where(bd => bd.doctorId == doctorId
                       && bd.isBlocked
                       && bd.date == request.dateOnly
                       && bd.timeSlot.HasValue)
                .Select(bd => bd.timeSlot!.Value)
                .ToListAsync();


            var schedule = await db.DoctorSchedules
               .Include(d => d.doctor)
               .Where(d => d.DoctorId == doctorId
                      && d.IsActive
                      && d.DayOfWeek == request.dateOnly.DayOfWeek)
               .FirstOrDefaultAsync();

            if (schedule == null)
                throw new BusinessException("Schedule.NotFound");

            var patient = await db.Patients
                .Include(u => u.user)
                .FirstOrDefaultAsync(u => u.userId == userId && u.user.isActive);

            if (patient == null)
                throw new BusinessException("Patient.NotFound");

            Patient actingPatient = patient;

            if (request.SubPatientId.HasValue)
            {
                var subPatient = await db.Patients
                    .FirstOrDefaultAsync(s => s.patientId == request.SubPatientId.Value
                                         && s.ParentPatientId == patient.patientId);

                if (subPatient == null)
                    throw new BusinessException("SubPatient.NotFoundOrNotOwned");

                actingPatient = subPatient;
            }
            FollowUp? followUp = null;
            if (request.FollowUpId.HasValue)
            {
                followUp = await db.FollowUps
                    .FirstOrDefaultAsync(f => f.Id == request.FollowUpId
                                         && f.DoctorId == doctorId
                                         && f.PatientId == actingPatient.patientId
                                         && f.Status == FollowUpStatus.Pending);
                if (followUp == null)
                    throw new BusinessException("FollowUp.NotFoundOrNotPending");
            }

            var hasExistingAppointment = await db.Appointments
                .AnyAsync(a => a.patientId == actingPatient.patientId
                    && a.doctorId == doctorId
                    && a.appointmentDate == request.dateOnly
                    && a.appointmentStatus == AppointmentStatus.Confirmed);
            if (hasExistingAppointment)
                throw new BusinessException("Appointment.AlreadyExists");

            var theoreticalSlots = generateTheoreticalSlots.GenerateTheoreticalSlot(
                schedule.StartTime, schedule.EndTime,
                schedule.SlotDurationMinutes ?? throw new BusinessException("Schedule.SlotDurationMissing"));

            var bookedSlots = await db.Appointments
                .Where(a => a.doctorId == doctorId
                       && (a.appointmentStatus == AppointmentStatus.Pending
                            || a.appointmentStatus == AppointmentStatus.Confirmed
                            || a.appointmentStatus == AppointmentStatus.CheckedIn
                            || a.appointmentStatus == AppointmentStatus.InProgress
                            || a.appointmentStatus == AppointmentStatus.Completed)
                       && a.appointmentDate == request.dateOnly)
                      .Select(a => a.timeSlot)
                      .ToListAsync();

            var isWholeDayBlocked = await db.DoctorBlockedDays
               .AnyAsync(bd => bd.doctorId == doctorId
                         && bd.isBlocked && bd.date == request.dateOnly
                         && bd.timeSlot == null);

            if (isWholeDayBlocked)
                throw new BusinessException("Doctor.DayBlocked");

            if (followUp != null && request.dateOnly > followUp.AllowFollowUpDate)
                throw new BusinessException("FollowUp.DateNotAllowed");

            var availableSlots = theoreticalSlots
                .Where(slot => slot.HasValue)
                .Select(slot => slot!.Value)
                .Except(bookedSlots.Where(b => b.HasValue).Select(b => b!.Value))
                .Except(isDayBlocked)
                .OrderBy(s => s)
                .ToList();

            if (request.dateOnly == today)
            {
                var nowTime = TimeOnly.FromDateTime(ClinicClock.Now);
                availableSlots = availableSlots.Where(slot => slot > nowTime).ToList();
            }

            availableSlots = availableSlots.OrderBy(s => s).ToList();


            if (!availableSlots.Contains(request.timeSlot))
            {
                if (availableSlots.Any())
                {
                    return new BookAppointmentRespesponse
                    {
                        Message = "هذا الموعد محجوز من قبل , يمكنك اختيار موعد اخر !",
                        Success = false,
                        AlternativeSlots = availableSlots
                    };

                }
                else
                {

                    db.Waitlists.Add(new Waitlist
                    {
                        PatientId = actingPatient.patientId,
                        DoctorId = doctorId,
                        PreferredDate = request.dateOnly,
                        Status = WaitlistStatus.Waiting,
                        CreatedAt = DateTime.UtcNow
                    });
                    await db.SaveChangesAsync();
                    return new BookAppointmentRespesponse
                    {
                        Message = "اليوم ممتلئ بالكامل , تم وضعك في قائمة الانتظار في حال توفر موعد سيتم اخبارك",
                        Success = false,
                        AlternativeSlots = null
                    };
                }
            }


            var newAppointment = new Appointment
            {
                patientId = actingPatient.patientId,
                timeSlot = request.timeSlot,
                appointmentDate = request.dateOnly,
                appointmentStatus = AppointmentStatus.Confirmed,
                doctorId = doctorId,
                updateAt = DateTime.UtcNow,
                createdAt = DateTime.UtcNow

            };
            using var transaction = await db.Database.BeginTransactionAsync();
            await db.Appointments.AddAsync(newAppointment);

            if (followUp != null)
            {
                followUp.Status = FollowUpStatus.Booked;
                followUp.ScheduledAppointment = newAppointment;
                followUp.UpdatedAt = DateTime.UtcNow;
                newAppointment.IsFollowUp = true;
            }

            await db.Notifications.AddAsync(new Notification
            {
                UserId = patient.userId!.Value,
                Type = NotificationType.Appointment,
                IsRead = false,
                CreatedAt = DateTime.UtcNow,
                Message = $"تم حجز موعد لك بتاريخ {request.dateOnly} الساعة {request.timeSlot} بنجاح."
            });

            await db.SaveChangesAsync();

            var auditEntry = auditLog.Build("BookAppointment", "Appointment", newAppointment.Id,
                newValue: new { newAppointment.doctorId, newAppointment.patientId, newAppointment.appointmentDate, newAppointment.timeSlot });

            if (auditEntry != null)
                db.AuditLogs.Add(auditEntry);
            await db.SaveChangesAsync();
            await transaction.CommitAsync();

            return new BookAppointmentRespesponse
            {
                Message = "تم حجز الموعد بنجاح",
                Success = true,
                AlternativeSlots = null
            };


        }
        public async Task<string> DeleteDoctorSlotAsync(int centerId, int userId, DeleteDoctorSlotRequest request)
        {
            var today = ClinicClock.Today;
            if (request.date < today)
                throw new BusinessException("Date.Invalid");

            var center = await sharedDbContext.MedicalCenters
                .FirstOrDefaultAsync(c => c.Id == centerId && c.CenterStatus == CenterStatus.Active);
            if (center == null)
                throw new BusinessException("Center.NotFound");

            using var db = contextFactory.CreateForCenter(centerId);

            var doctor = await db.Doctors
                .Include(u => u.user)
                .FirstOrDefaultAsync(d => d.userId == userId
                                     && d.user.isActive);


            if (doctor == null)
                throw new BusinessException("Doctor.NotFound");

            var schedule = await db.DoctorSchedules
                .FirstOrDefaultAsync(d => d.DoctorId == doctor.Id
                                     && d.IsActive
                                     && d.DayOfWeek == request.date.DayOfWeek);

            if (schedule == null)
                throw new BusinessException("Schedule.NotFound");

            var doctorId = doctor.Id;

            var alreadyBlocked = await db.DoctorBlockedDays
                .AnyAsync(d => d.doctorId == doctor.Id
                          && d.date == request.date
                          && d.timeSlot == request.timeSlot
                          && d.isBlocked);

            if (alreadyBlocked)
                throw new BusinessException("Slot.AlreadyBlocked");

            var bookedSlot = await db.Appointments
                .Include(p => p.Patient)
                .ThenInclude(u => u.user)
                .Where(a => a.doctorId == doctorId
                       && a.appointmentStatus == AppointmentStatus.Confirmed
                       && a.appointmentDate == request.date
                       && a.timeSlot == request.timeSlot
                ).FirstOrDefaultAsync();


            if (bookedSlot != null)
            {
                bookedSlot.appointmentStatus = AppointmentStatus.Cancelled;
                bookedSlot.cancellationReason = request.Reason ?? "تم حجب هذا الموعد من قبل الطبيب";
                bookedSlot.updateAt = DateTime.UtcNow;

                var followUp = await db.FollowUps
                .FirstOrDefaultAsync(f => f.DoctorId == doctorId
                       && f.Status == FollowUpStatus.Booked
                       && f.ScheduledAppointmentId == bookedSlot.Id);

                if (followUp != null)
                {
                    followUp.Status = FollowUpStatus.Pending;
                    followUp.AllowFollowUpDate = followUp.AllowFollowUpDate?.AddDays(8);
                }

                await db.PostponedServices.AddAsync(
                    new PostponedService
                    {
                        PatientId = bookedSlot.patientId,
                        CreatedByUserId = userId,
                        Type = PostponeType.DoctorAppointment,
                        AppointmentId = bookedSlot.Id,
                        Reason = request.Reason ?? "تم إلغاء الموعد من قبل الطبيب.",
                        Status = PostponeStatus.Active,
                        CreatedAt = DateTime.UtcNow
                    });

                db.Notifications.Add(new Notification
                {
                    UserId = bookedSlot.Patient.NotifiableUserId,
                    Message = "نأسف لإبلاغكم بإلغاء موعدكم من قبل الطبيب. يرجى حجز موعد جديد.",
                    CreatedAt = DateTime.UtcNow,
                    Type = NotificationType.Cancellation,
                    IsRead = false
                });
            }
            db.DoctorBlockedDays.Add(
            new DoctorBlockedDay
            {
                doctorId = doctorId,
                date = request.date,
                isBlocked = true,
                timeSlot = request.timeSlot,
                Reason = request.Reason,
                CreatedAt = DateTime.UtcNow
            });


            var auditEntry = auditLog.Build("BlockDoctorSlot", "Appointment", bookedSlot?.Id,
                newValue: new { doctorId, date = request.date, timeSlot = request.timeSlot, request.Reason });

            if (auditEntry != null)
                db.AuditLogs.Add(auditEntry);
            await db.SaveChangesAsync();

            return "تم الغاء الموعد المحدد في نجاح.";

        }

        public async Task<string> CancelAppointmentAsync(int centerId, int doctorId, int userId, CancelAppointmentRequest request)
        {
            var center = await sharedDbContext.MedicalCenters
                .FirstOrDefaultAsync(c => c.Id == centerId && c.CenterStatus == CenterStatus.Active);

            if (center == null)
                throw new BusinessException("Center.NotFound");

            using var db = contextFactory.CreateForCenter(centerId);

            var doctor = await db.Doctors
                .Include(u => u.user)
                .FirstOrDefaultAsync(d => d.Id == doctorId
                                     && d.user.isActive);

            if (doctor == null)
                throw new BusinessException("Doctor.NotFound");


            var patient = await db.Patients
                .Include(u => u.user)
                .FirstOrDefaultAsync(u => u.userId == userId
                                     && u.user.isActive);
            if (patient == null)
                throw new BusinessException("Patient.NotFound");

            Patient actingPatient = patient;

            if (request.SubPatientId.HasValue)
            {
                var subPatient = await db.Patients
                    .FirstOrDefaultAsync(s => s.patientId == request.SubPatientId.Value
                                         && s.ParentPatientId == patient.patientId);

                if (subPatient == null)
                    throw new BusinessException("SubPatient.NotFoundOrNotOwned");

                actingPatient = subPatient;
            }

            var appointment = await db.Appointments
                .Include(p => p.Patient)
                .Where(a => a.doctorId == doctorId
                       && a.patientId == actingPatient.patientId
                       && a.appointmentStatus == AppointmentStatus.Confirmed
                       && a.appointmentDate == request.date
                       && a.timeSlot == request.timeSlot
                ).FirstOrDefaultAsync();

            if (appointment == null)
                throw new BusinessException("Appointment.NotFound");

            var followUp = await db.FollowUps
                .FirstOrDefaultAsync(f => f.DoctorId == doctorId
                                    && f.Status == FollowUpStatus.Booked
                                    && f.ScheduledAppointmentId == appointment.Id
                                    && f.PatientId == actingPatient.patientId);

            if (followUp != null)
            {
                followUp.Status = FollowUpStatus.Cancelled;
            }

            appointment.appointmentStatus = AppointmentStatus.Cancelled;
            appointment.updateAt = DateTime.UtcNow;
            appointment.cancellationReason = request.Resone!=null ? request.Resone : null;

            await db.Notifications.AddAsync(new Notification
            {
                UserId = patient.userId!.Value,
                Type = NotificationType.Cancellation,
                IsRead = false,
                CreatedAt = DateTime.UtcNow,
                Message = "الغاء موعد."
            });

            using var promotionTx = await db.Database.BeginTransactionAsync();

            var promoted = await PromoteNextWaitingAsync(db, doctorId, request.date, request.timeSlot,
                receptionistId: null);

            var auditEntry = auditLog.Build("CancelAppointment", "Appointment", appointment.Id,
               newValue: new { request.Resone });

            if (auditEntry != null)
                db.AuditLogs.Add(auditEntry);

            try
            {
                await db.SaveChangesAsync();
            }
            catch (DbUpdateException) when (promoted != null)
            {

                throw new BusinessException("Appointment.NotFound");
            }

            if (promoted != null)
            {
                await db.Waitlists
                    .Where(w => w.Id == promoted.Value.WaitListId)
                    .ExecuteUpdateAsync(s => s.SetProperty(w => w.PromotedAppointmentId, (int?)promoted.Value.Appointment.Id));
            }

            await promotionTx.CommitAsync();

            return "تم الغاء موعدك بنجاح";
        }

        public async Task<BookAppointmentRespesponse> RescheduleAppointmentAsync(int centerId, int doctorId, int userId, RescheduleAppointmentRequest request)
        {
            var today = ClinicClock.Today;
            if (request.date < today)
                throw new BusinessException("Date.Invalid");

            var center = await sharedDbContext.MedicalCenters
                .Where(c => c.Id == centerId && c.CenterStatus == CenterStatus.Active)
                .FirstOrDefaultAsync();

            if (center == null)
                throw new BusinessException("Center.NotFound");

            using var db = contextFactory.CreateForCenter(centerId);

            var patient = await db.Patients
               .Include(p => p.user)
               .FirstOrDefaultAsync(p => p.userId == userId
                                    && p.user.isActive);
            if (patient == null)
                throw new BusinessException("Patient.NotFound");

            Patient actingPatient = patient;

            if (request.SubPatientId.HasValue)
            {
                var subPatient = await db.Patients
                    .FirstOrDefaultAsync(s => s.patientId == request.SubPatientId.Value
                                         && s.ParentPatientId == patient.patientId);

                if (subPatient == null)
                    throw new BusinessException("SubPatient.NotFoundOrNotOwned");

                actingPatient = subPatient;
            }

            var doctor = await db.Doctors
                 .Include(u => u.user)
                 .FirstOrDefaultAsync(d => d.Id == doctorId
                                      && d.user.isActive);

            if (doctor == null)
                throw new BusinessException("Doctor.NotFound");

            var appintment = await db.Appointments
                .Include(p => p.Patient)
                .Where(a => a.Id == request.appointmentId
                       && a.doctorId == doctor.Id
                       && a.patientId == actingPatient.patientId
                       && a.appointmentStatus == AppointmentStatus.Confirmed)
                .FirstOrDefaultAsync();

            if (appintment == null)
                throw new BusinessException("Appointment.NotFound");

            var isWholeDayBlocked = await db.DoctorBlockedDays
                .AnyAsync(bd => bd.doctorId == doctorId
                          && bd.isBlocked
                          && bd.date == request.date
                          && bd.timeSlot == null);

            if (isWholeDayBlocked)
                throw new BusinessException("Doctor.DayBlocked");

            var schedule = await db.DoctorSchedules
               .Include(d => d.doctor)
               .Where(d => d.DoctorId == doctorId
                      && d.IsActive
                      && d.DayOfWeek == request.date.DayOfWeek)
               .FirstOrDefaultAsync();

            if (schedule == null)
                if (schedule == null)
                    throw new BusinessException("Schedule.NotFound");

            var theoreticalSlots = generateTheoreticalSlots.GenerateTheoreticalSlot(
                schedule.StartTime, schedule.EndTime,
                schedule.SlotDurationMinutes ?? throw new BusinessException("Schedule.SlotDurationMissing"));

            var bookedSlots = await db.Appointments
                 .Where(a => a.doctorId == doctorId
                 && (a.appointmentStatus == AppointmentStatus.Pending
                      || a.appointmentStatus == AppointmentStatus.Confirmed
                      || a.appointmentStatus == AppointmentStatus.CheckedIn
                      || a.appointmentStatus == AppointmentStatus.InProgress
                      || a.appointmentStatus == AppointmentStatus.Completed)
                 && a.appointmentDate == request.date)
                .Select(a => a.timeSlot)
                .ToListAsync();

            var blockedSlots = await db.DoctorBlockedDays
                .Where(bd => bd.doctorId == doctorId
                 && bd.isBlocked
                 && bd.date == request.date
                 && bd.timeSlot.HasValue)
                .Select(bd => bd.timeSlot!.Value)
                .ToListAsync();

            var availableSlots = theoreticalSlots
                .Where(slot => slot.HasValue)
                .Select(slot => slot!.Value)
                .Except(bookedSlots.Where(b => b.HasValue).Select(b => b!.Value))
                .Except(blockedSlots)
                .ToList();

            if (request.date == today)
            {
                var nowTime = TimeOnly.FromDateTime(ClinicClock.Now);
                availableSlots = availableSlots.Where(slot => slot > nowTime).ToList();
            }

            availableSlots = availableSlots.OrderBy(s => s).ToList();

            if (!availableSlots.Contains(request.timeSlot))
            {

                return new BookAppointmentRespesponse
                {
                    Message = availableSlots.Any()
                        ? "هذا الموعد محجوز، يمكنك اختيار موعد آخر!"
                        : "لا يوجد مواعيد متاحة لهذا اليوم، يمكنك البقاء في موعدك الحالي.",
                    Success = false,
                    AlternativeSlots = availableSlots.Any() ? availableSlots : null
                };

            }
            if (appintment.RescheduleCount >= 3)
            {
                return new BookAppointmentRespesponse
                {
                    Message = "لقد تجاوزت العدد المسموح به لإعادة جدولة موعدك!",
                    Success = false,
                    AlternativeSlots = null
                };
            }

            var oldDate = appintment.appointmentDate;
            var oldTimeSlot = appintment.timeSlot;

            appintment.appointmentDate = request.date;
            appintment.timeSlot = request.timeSlot;
            appintment.RescheduleCount++;
            appintment.ReminderSent = false;
            appintment.updateAt = DateTime.UtcNow;

            await db.Notifications.AddAsync(new Notification
            {
                UserId = patient.userId!.Value,
                IsRead = false,
                CreatedAt = DateTime.UtcNow,
                Message = "تم اعادة جدولة موعدك بنجاح.",
                Type = NotificationType.Appointment
            });

            var auditEntry = auditLog.Build("RescheduleAppointment", "Appointment", appintment.Id,
                oldValue: new { date = oldDate, timeSlot = oldTimeSlot },
                newValue: new { date = request.date, timeSlot = request.timeSlot });

            if (auditEntry != null)
                db.AuditLogs.Add(auditEntry);
            await db.SaveChangesAsync();

            return new BookAppointmentRespesponse
            {
                Message = "تم اعادة جدولة موعدك بنجاح.",
                Success = true,
                AlternativeSlots = null
            };

        }
        public async Task<string> JoinWaitListAsync(int centerId, int doctorId, int userId, DateOnly date, int? subPatientId)
        {
            var today = ClinicClock.Today;
            if (date < today)
                throw new BusinessException("Date.Invalid");

            var center = await sharedDbContext.MedicalCenters
                .FirstOrDefaultAsync(c => c.Id == centerId
                                     && c.CenterStatus == CenterStatus.Active);

            if (center == null)
                throw new BusinessException("Center.NotFound");

            using var db = contextFactory.CreateForCenter(centerId);

            var doctor = await db.Doctors
                .Include(u => u.user)
                .FirstOrDefaultAsync(d => d.Id == doctorId
                                     && d.user.isActive);

            if (doctor == null)
                throw new BusinessException("Doctor.NotFound");

            var patient = await db.Patients
                .Include(p => p.user)
                .FirstOrDefaultAsync(p => p.userId == userId
                                     && p.user.isActive);

            if (patient == null)
                throw new BusinessException("Patient.NotFound");

            Patient actingPatient = patient;

            if (subPatientId.HasValue)
            {
                var subPatient = await db.Patients
                    .FirstOrDefaultAsync(s => s.patientId == subPatientId.Value
                                         && s.ParentPatientId == patient.patientId);

                if (subPatient == null)
                    throw new BusinessException("SubPatient.NotFoundOrNotOwned");

                actingPatient = subPatient;
            }
            var available = await GetAvailableDoctorSlot(centerId, doctorId, date);
            if (available.dateAvailable.Any())
                throw new BusinessException("Waitlist.SlotsAvailable");

            var alreadyInWaitlist = await db.Waitlists
                .AnyAsync(w => w.DoctorId == doctorId
                       && w.PatientId == actingPatient.patientId
                       && w.Status == WaitlistStatus.Waiting
                       && w.PreferredDate == date);


            if (alreadyInWaitlist)
                throw new BusinessException("Waitlist.AlreadyJoined");

            var waitlistEntry = new Waitlist
            {
                PatientId = actingPatient.patientId,
                DoctorId = doctorId,
                PreferredDate = date,
                CreatedAt = DateTime.UtcNow,
                Status = WaitlistStatus.Waiting,
            };
            using var transaction = await db.Database.BeginTransactionAsync();
            await db.Waitlists.AddAsync(waitlistEntry);
            await db.SaveChangesAsync();

            var auditEntry = auditLog.Build("JoinWaitList", "Waitlist", waitlistEntry.Id,
                newValue: new { doctorId, preferredDate = date });

            if (auditEntry != null)
                db.AuditLogs.Add(auditEntry);
            await db.SaveChangesAsync();
            await transaction.CommitAsync();

            return "تم إضافتك لقائمة الانتظار، سيتم إعلامك عند توفر موعد.";

        }

        public async Task<PagedResult<GetPatientWaitList>> GetPatientsWaitListsAsync(int centerId, int doctorId, DateOnly date, PagedRequest request)
        {

            var center = await sharedDbContext.MedicalCenters
                .FirstOrDefaultAsync(c => c.Id == centerId
                                     && c.CenterStatus == CenterStatus.Active);

            if (center == null)
                throw new BusinessException("Center.NotFound");

            using var db = contextFactory.CreateForCenter(centerId);

            var doctor = await db.Doctors
                .Include(u => u.user)
                .FirstOrDefaultAsync(d => d.Id == doctorId
                                     && d.user.isActive);

            if (doctor == null)
                throw new BusinessException("Doctor.NotFound");

            var query = db.Waitlists
                .Include(p => p.Patient)
                .Where(d => d.DoctorId == doctor.Id
                       && d.PreferredDate == date)
                .OrderBy(w => w.Status == WaitlistStatus.Waiting ? 0 : 1)
                .ThenBy(w => w.CreatedAt)
                .Select(w => new GetPatientWaitList
                {
                    WaitLisId = w.Id,
                    PatientId = w.PatientId,
                    PatientName = w.Patient.userId != null
                    ? w.Patient.user.firstName + " " + w.Patient.user.lastName
                    : w.Patient.FirstName + " " + w.Patient.LastName,
                    PhoneNumber = w.Patient.userId != null ? w.Patient.user.phoneNumber : w.Patient.ParentPatient.user.phoneNumber,
                    Email = w.Patient.userId != null ? w.Patient.user.email : w.Patient.ParentPatient.user.email,
                    status = w.Status,
                    date = w.PreferredDate

                });

            return await query.ToPagedResultAsync(request.PageNumber, request.PageSize);

        }

        public async Task<GetPatientWaitList> GetPatientWaitListsAsync(int centerId, int doctorId, int userId, DateOnly date, int? subPatientId)
        {
            var center = await sharedDbContext.MedicalCenters
                .FirstOrDefaultAsync(c => c.Id == centerId
                                     && c.CenterStatus == CenterStatus.Active);

            if (center == null)
                throw new BusinessException("Center.NotFound");

            using var db = contextFactory.CreateForCenter(centerId);

            var doctor = await db.Doctors
                .Include(u => u.user)
                .FirstOrDefaultAsync(d => d.Id == doctorId
                                     && d.user.isActive);

            if (doctor == null)
                throw new BusinessException("Doctor.NotFound");

            var patient = await db.Patients
                .Include(p => p.user)
                .FirstOrDefaultAsync(p => p.userId == userId
                                     && p.user.isActive);

            if (patient == null)
                throw new BusinessException("Patient.NotFound");

            Patient actingPatient = patient;

            if (subPatientId.HasValue)
            {
                var subPatient = await db.Patients
                    .FirstOrDefaultAsync(s => s.patientId == subPatientId.Value
                                         && s.ParentPatientId == patient.patientId);

                if (subPatient == null)
                    throw new BusinessException("SubPatient.NotFoundOrNotOwned");

                actingPatient = subPatient;
            }

            var waitList = await db.Waitlists
                .Include(p => p.Patient)
                .Where(w => w.PatientId == actingPatient.patientId
                                     && w.DoctorId == doctorId
                                     && w.PreferredDate == date)
                .Select(n => new GetPatientWaitList
                {
                    WaitLisId = n.Id,
                    PatientId = n.PatientId,
                    PatientName = n.Patient.userId != null
                    ? n.Patient.user.firstName + " " + n.Patient.user.lastName
                    : n.Patient.FirstName + " " + n.Patient.LastName,
                    PhoneNumber = n.Patient.userId != null ? n.Patient.user.phoneNumber : n.Patient.ParentPatient.user.phoneNumber,
                    Email = n.Patient.userId != null ? n.Patient.user.email : n.Patient.ParentPatient.user.email,
                    status = n.Status,
                    date = n.PreferredDate
                }).FirstOrDefaultAsync();

            if (waitList == null)
                throw new BusinessException("WaitList.NotFound");

            return waitList;
        }

        public async Task<GetDoctorSummaryResponse> GetDoctorAsync(int centerId, int doctorId)
        {
            var center = await sharedDbContext.MedicalCenters
                .FirstOrDefaultAsync(c => c.Id == centerId
                                     && c.CenterStatus == CenterStatus.Active);

            if (center == null)
                throw new BusinessException("Center.NotFound");

            using var db = contextFactory.CreateForCenter(centerId);

            var result = await db.Doctors
               .Include(u => u.user)
               .Where(d => d.Id == doctorId && d.user.isActive)
               .Select(doctor => new GetDoctorSummaryResponse
               {
                   DoctorId = doctor.Id,
                   DoctorName = doctor.user.firstName + " " + doctor.user.lastName,
                   Bio = doctor.Bio,
                   Specialization = doctor.Specialization,
                   AvrageRating = doctor.doctorRatings.Any() ? doctor.doctorRatings.Average(r => r.Rating) : 0,
                   Reviews = doctor.doctorRatings.Select(r => r.Review).ToList()
               })
               .FirstOrDefaultAsync();

            if (result == null)
                throw new BusinessException("Doctor.NotFound");

            return result;
        }


        public async Task<PagedResult<GetDoctorsResponseDto>> GetDoctorsAsync(int centerId, PagedRequest request)
        {
            var center = await sharedDbContext.MedicalCenters
                 .FirstOrDefaultAsync(c => c.Id == centerId && c.CenterStatus == CenterStatus.Active);
            if (center == null)
                throw new BusinessException("Center.NotFound");

            using var db = contextFactory.CreateForCenter(centerId);

            var query = db.Departments
                .OrderBy(d => d.Name)
                .Select(p => new GetDoctorsResponseDto
                {
                    DepartmentId = p.Id,
                    DepartmentName = p.Name,
                    DepartmentDescription = p.Description,
                    DepartmentImageUrl = p.ImageUrl,
                    Doctors = p.Doctors
                        .Where(a => a.user.isActive)
                        .Select(a => new DoctorsSummaryDto
                        {
                            DoctorId = a.Id,
                            DoctorName = a.user.firstName + " " + a.user.lastName,
                            isActive = a.user.isActive,
                            AvrageRating = a.doctorRatings.Any() ? a.doctorRatings.Average(r => r.Rating) : 0
                        }).ToList()
                });

            return await query.ToPagedResultAsync(request.PageNumber, request.PageSize);
        }

        public async Task<BookAppointmentRespesponse> ReceptionistBookAppointmentAsync(int centerId, int userId, int doctorId, ReceptionistBookRequestDto request)
        {
            var today = ClinicClock.Today;
            if (request.dateOnly < today)
                throw new BusinessException("Date.Invalid");

            var center = await sharedDbContext.MedicalCenters
                .FirstOrDefaultAsync(c => c.Id == centerId
                                     && c.CenterStatus == CenterStatus.Active);

            if (center == null)
                throw new BusinessException("Center.NotFound");

            using var db = contextFactory.CreateForCenter(centerId);

            var receptionist = await db.Users
                .FirstOrDefaultAsync(u => u.Id == userId
                                     && u.isActive
                                     && u.role == userRole.Receptionist);

            if (receptionist == null)
                throw new BusinessException("Receptionist.NotFound");

            var doctor = await db.Doctors
                .Include(u => u.user)
                .FirstOrDefaultAsync(d => d.Id == doctorId
                                     && d.user.isActive);

            if (doctor == null)
                throw new BusinessException("Doctor.NotFound");

            var patient = await db.Patients
                .Include(u => u.user)
                .FirstOrDefaultAsync(p => p.patientId == request.PatientId
                                     && p.user.isActive);

            if (patient == null)
                throw new BusinessException("Patient.NotFound");

            Patient actingPatient = patient;

            if (request.SubPatientId.HasValue)
            {
                var subPatient = await db.Patients
                    .FirstOrDefaultAsync(s => s.patientId == request.SubPatientId.Value
                                         && s.ParentPatientId == patient.patientId);

                if (subPatient == null)
                    throw new BusinessException("SubPatient.NotFoundOrNotOwned");

                actingPatient = subPatient;
            }

            var isDayBlocked = await db.DoctorBlockedDays
               .Where(bd => bd.doctorId == doctorId
                      && bd.isBlocked
                      && bd.date == request.dateOnly
                      && bd.timeSlot.HasValue)
               .Select(bd => bd.timeSlot!.Value)
               .ToListAsync();


            var schedule = await db.DoctorSchedules
               .Include(d => d.doctor)
               .Where(d => d.DoctorId == doctorId
                      && d.IsActive
                      && d.DayOfWeek == request.dateOnly.DayOfWeek)
               .FirstOrDefaultAsync();

            if (schedule == null)
                throw new BusinessException("Schedule.NotFound");

            FollowUp? followUp = null;
            if (request.FollowUpId.HasValue)
            {
                followUp = await db.FollowUps
                    .FirstOrDefaultAsync(f => f.Id == request.FollowUpId
                                         && f.DoctorId == doctorId
                                         && f.PatientId == actingPatient.patientId
                                         && f.Status == FollowUpStatus.Pending);
                if (followUp == null)
                    throw new BusinessException("FollowUp.NotFoundOrNotPending");
            }

            var hasExistingAppointment = await db.Appointments
                            .AnyAsync(a => a.patientId == actingPatient.patientId
                                && a.doctorId == doctorId
                                && a.appointmentDate == request.dateOnly
                                && a.appointmentStatus == AppointmentStatus.Confirmed);

            if (hasExistingAppointment)
                throw new BusinessException("Appointment.AlreadyExists");

            var theoreticalSlots = generateTheoreticalSlots.GenerateTheoreticalSlot(
                schedule.StartTime, schedule.EndTime,
                schedule.SlotDurationMinutes ?? throw new BusinessException("Schedule.SlotDurationMissing"));

            var bookedSlots = await db.Appointments
                .Where(a => a.doctorId == doctorId
                       && (a.appointmentStatus == AppointmentStatus.Pending
                            || a.appointmentStatus == AppointmentStatus.Confirmed
                            || a.appointmentStatus == AppointmentStatus.CheckedIn
                            || a.appointmentStatus == AppointmentStatus.InProgress
                            || a.appointmentStatus == AppointmentStatus.Completed)
                       && a.appointmentDate == request.dateOnly)
                      .Select(a => a.timeSlot)
                      .ToListAsync();

            var isWholeDayBlocked = await db.DoctorBlockedDays
               .AnyAsync(bd => bd.doctorId == doctorId
                         && bd.isBlocked && bd.date == request.dateOnly
                         && bd.timeSlot == null);

            if (isWholeDayBlocked)
                throw new BusinessException("Doctor.DayBlocked");

            if (followUp != null && request.dateOnly > followUp.AllowFollowUpDate)
                throw new BusinessException("FollowUp.DateNotAllowed");

            var availableSlots = theoreticalSlots
                .Where(slot => slot.HasValue)
                .Select(slot => slot!.Value)
                .Except(bookedSlots.Where(b => b.HasValue).Select(b => b!.Value))
                .Except(isDayBlocked)
                .OrderBy(s => s)
                .ToList();

            if (request.dateOnly == ClinicClock.Today)
            {
                var nowTime = TimeOnly.FromDateTime(ClinicClock.Now);
                availableSlots = availableSlots.Where(slot => slot > nowTime).ToList();
            }

            availableSlots = availableSlots.OrderBy(s => s).ToList();


            if (!availableSlots.Contains(request.timeSlot))
            {
                if (availableSlots.Any())
                {
                    return new BookAppointmentRespesponse
                    {
                        Message = "هذا الموعد محجوز من قبل , يمكنك اختيار موعد اخر !",
                        Success = false,
                        AlternativeSlots = availableSlots
                    };

                }
                else
                {

                    db.Waitlists.Add(new Waitlist
                    {
                        PatientId = actingPatient.patientId,
                        DoctorId = doctorId,
                        PreferredDate = request.dateOnly,
                        Status = WaitlistStatus.Waiting,
                        CreatedAt = DateTime.UtcNow
                    });
                    await db.SaveChangesAsync();
                    return new BookAppointmentRespesponse
                    {
                        Message = "اليوم ممتلئ بالكامل , تم وضعك في قائمة الانتظار في حال توفر موعد سيتم اخبارك",
                        Success = false,
                        AlternativeSlots = null
                    };
                }
            }


            var newAppointment = new Appointment
            {
                patientId = actingPatient.patientId,
                timeSlot = request.timeSlot,
                appointmentDate = request.dateOnly,
                appointmentStatus = AppointmentStatus.Confirmed,
                doctorId = doctorId,
                updateAt = DateTime.UtcNow,
                createdAt = DateTime.UtcNow,
                ReceptionistId = userId
            };
            using var transaction = await db.Database.BeginTransactionAsync();
            await db.Appointments.AddAsync(newAppointment);

            if (followUp != null)
            {
                followUp.Status = FollowUpStatus.Booked;
                followUp.ScheduledAppointment = newAppointment;
                followUp.UpdatedAt = DateTime.UtcNow;
                newAppointment.IsFollowUp = true;
            }

            await db.Notifications.AddAsync(new Notification
            {
                UserId = patient.userId!.Value,
                Type = NotificationType.Appointment,
                IsRead = false,
                CreatedAt = DateTime.UtcNow,
                Message = $"تم حجز موعد لك بتاريخ {request.dateOnly} الساعة {request.timeSlot} من قبل الاستقبال."
            });

            await db.SaveChangesAsync();

            var auditEntry = auditLog.Build("BookAppointment", "Appointment", newAppointment.Id,
                newValue: new { newAppointment.doctorId, newAppointment.patientId, newAppointment.appointmentDate, newAppointment.timeSlot });

            if (auditEntry != null)
                db.AuditLogs.Add(auditEntry);
            await db.SaveChangesAsync();
            await transaction.CommitAsync();

            return new BookAppointmentRespesponse
            {
                Message = "تم حجز الموعد بنجاح",
                Success = true,
                AlternativeSlots = null
            };
        }


        public async Task<string> ReceptionistCancelAppointmentAsync(int centerId, int doctorId, int userId, ReceptionistCancelAppointmentRequest request)
        {
            var center = await sharedDbContext.MedicalCenters
                .FirstOrDefaultAsync(c => c.Id == centerId && c.CenterStatus == CenterStatus.Active);

            if (center == null)
                throw new BusinessException("Center.NotFound");

            using var db = contextFactory.CreateForCenter(centerId);

            var receptionist = await db.Users
                .FirstOrDefaultAsync(u => u.Id == userId
                                     && u.isActive
                                     && u.role == userRole.Receptionist);

            if (receptionist == null)
                throw new BusinessException("Receptionist.NotFound");

            var doctor = await db.Doctors
                .Include(u => u.user)
                .FirstOrDefaultAsync(d => d.Id == doctorId
                                     && d.user.isActive);

            if (doctor == null)
                throw new BusinessException("Doctor.NotFound");


            var patient = await db.Patients
                .Include(u => u.user)
                .FirstOrDefaultAsync(u => u.patientId == request.PatientId
                                     && u.user.isActive);
            if (patient == null)
                throw new BusinessException("Patient.NotFound");


            Patient actingPatient = patient;

            if (request.SubPatientId.HasValue)
            {
                var subPatient = await db.Patients
                    .FirstOrDefaultAsync(s => s.patientId == request.SubPatientId.Value
                                         && s.ParentPatientId == patient.patientId);

                if (subPatient == null)
                    throw new BusinessException("SubPatient.NotFoundOrNotOwned");

                actingPatient = subPatient;
            }

            var appointment = await db.Appointments
                .Include(p => p.Patient)
                .Where(a => a.doctorId == doctorId
                       && a.patientId == actingPatient.patientId
                       && a.appointmentStatus == AppointmentStatus.Confirmed
                       && a.appointmentDate == request.date
                       && a.timeSlot == request.timeSlot
                ).FirstOrDefaultAsync();

            if (appointment == null)
                throw new BusinessException("Appointment.NotFound");

            var followUp = await db.FollowUps
                .FirstOrDefaultAsync(f => f.DoctorId == doctorId
                                    && f.Status == FollowUpStatus.Booked
                                    && f.ScheduledAppointmentId == appointment.Id
                                    && f.PatientId == actingPatient.patientId);

            if (followUp != null)
            {
                followUp.Status = FollowUpStatus.Cancelled;
            }

            appointment.appointmentStatus = AppointmentStatus.Cancelled;
            appointment.updateAt = DateTime.UtcNow;
            appointment.cancellationReason = request.Resone;

            await db.Notifications.AddAsync(new Notification
            {
                UserId = patient.userId!.Value,
                Type = NotificationType.Cancellation,
                IsRead = false,
                CreatedAt = DateTime.UtcNow,
                Message = "الغاء موعد."
            });

            using var promotionTx = await db.Database.BeginTransactionAsync();

            var promoted = await PromoteNextWaitingAsync(db, doctorId, request.date, request.timeSlot,
                receptionistId: userId);

            var auditEntry = auditLog.Build("CancelAppointment", "Appointment", appointment.Id,
               newValue: new { request.Resone });

            if (auditEntry != null)
                db.AuditLogs.Add(auditEntry);

            try
            {
                await db.SaveChangesAsync();
            }
            catch (DbUpdateException) when (promoted != null)
            {
                throw new BusinessException("Appointment.NotFound");
            }

            if (promoted != null)
            {
                await db.Waitlists
                    .Where(w => w.Id == promoted.Value.WaitListId)
                    .ExecuteUpdateAsync(s => s.SetProperty(w => w.PromotedAppointmentId, (int?)promoted.Value.Appointment.Id));
            }

            await promotionTx.CommitAsync();

            return "تم الغاء الموعد بنجاح";
        }

        public async Task<BookAppointmentRespesponse> ReceptionistRescheduleAppointmentAsync(int centerId, int doctorId, int userId, ReceptionistRescheduleAppointmentRequest request)
        {
            var today = ClinicClock.Today;
            if (request.date < today)
                throw new BusinessException("Date.Invalid");

            var center = await sharedDbContext.MedicalCenters
                .Where(c => c.Id == centerId && c.CenterStatus == CenterStatus.Active)
                .FirstOrDefaultAsync();

            if (center == null)
                throw new BusinessException("Center.NotFound");

            using var db = contextFactory.CreateForCenter(centerId);

            var receptionist = await db.Users
                .FirstOrDefaultAsync(u => u.Id == userId
                                     && u.isActive
                                     && u.role == userRole.Receptionist);

            if (receptionist == null)
                throw new BusinessException("Receptionist.NotFound");

            var patient = await db.Patients
               .Include(p => p.user)
               .FirstOrDefaultAsync(p => p.patientId == request.PatientId
                                    && p.user.isActive);
            if (patient == null)
                throw new BusinessException("Patient.NotFound");

            Patient actingPatient = patient;

            if (request.SubPatientId.HasValue)
            {
                var subPatient = await db.Patients
                    .FirstOrDefaultAsync(s => s.patientId == request.SubPatientId.Value
                                         && s.ParentPatientId == patient.patientId);

                if (subPatient == null)
                    throw new BusinessException("SubPatient.NotFoundOrNotOwned");

                actingPatient = subPatient;
            }

            var doctor = await db.Doctors
                 .Include(u => u.user)
                 .FirstOrDefaultAsync(d => d.Id == doctorId
                                      && d.user.isActive);

            if (doctor == null)
                throw new BusinessException("Doctor.NotFound");

            var appintment = await db.Appointments
                .Include(p => p.Patient)
                .Where(a => a.Id == request.appointmentId
                       && a.doctorId == doctor.Id
                       && a.patientId == actingPatient.patientId
                       && a.appointmentStatus == AppointmentStatus.Confirmed)
                .FirstOrDefaultAsync();

            if (appintment == null)
                throw new BusinessException("Appointment.NotFound");

            var isWholeDayBlocked = await db.DoctorBlockedDays
                .AnyAsync(bd => bd.doctorId == doctorId
                          && bd.isBlocked
                          && bd.date == request.date
                          && bd.timeSlot == null);

            if (isWholeDayBlocked)
                throw new BusinessException("Doctor.DayBlocked");

            var schedule = await db.DoctorSchedules
               .Include(d => d.doctor)
               .Where(d => d.DoctorId == doctorId
                      && d.IsActive
                      && d.DayOfWeek == request.date.DayOfWeek)
               .FirstOrDefaultAsync();

            if (schedule == null)
                throw new BusinessException("Schedule.NotFound");

            var theoreticalSlots = generateTheoreticalSlots.GenerateTheoreticalSlot(
                schedule.StartTime, schedule.EndTime,
                schedule.SlotDurationMinutes ?? throw new BusinessException("Schedule.SlotDurationMissing"));

            var bookedSlots = await db.Appointments
                 .Where(a => a.doctorId == doctorId
                 && (a.appointmentStatus == AppointmentStatus.Pending
                    || a.appointmentStatus == AppointmentStatus.Confirmed
                    || a.appointmentStatus == AppointmentStatus.CheckedIn
                    || a.appointmentStatus == AppointmentStatus.InProgress
                    || a.appointmentStatus == AppointmentStatus.Completed)
                 && a.appointmentDate == request.date)
                .Select(a => a.timeSlot)
                .ToListAsync();

            var blockedSlots = await db.DoctorBlockedDays
                .Where(bd => bd.doctorId == doctorId
                 && bd.isBlocked
                 && bd.date == request.date
                 && bd.timeSlot.HasValue)
                .Select(bd => bd.timeSlot!.Value)
                .ToListAsync();

            var availableSlots = theoreticalSlots
                .Where(slot => slot.HasValue)
                .Select(slot => slot!.Value)
                .Except(bookedSlots.Where(b => b.HasValue).Select(b => b!.Value))
                .Except(blockedSlots)
                .ToList();

            if (request.date == today)
            {
                var nowTime = TimeOnly.FromDateTime(ClinicClock.Now);
                availableSlots = availableSlots.Where(slot => slot > nowTime).ToList();
            }

            availableSlots = availableSlots.OrderBy(s => s).ToList();

            if (!availableSlots.Contains(request.timeSlot))
            {

                return new BookAppointmentRespesponse
                {
                    Message = availableSlots.Any()
                        ? "هذا الموعد محجوز، يمكنك اختيار موعد آخر!"
                        : "لا يوجد مواعيد متاحة لهذا اليوم، يمكنك البقاء في موعدك الحالي.",
                    Success = false,
                    AlternativeSlots = availableSlots.Any() ? availableSlots : null
                };

            }
            if (appintment.RescheduleCount >= 3)
            {
                return new BookAppointmentRespesponse
                {
                    Message = "لقد تجاوزت العدد المسموح به لإعادة جدولة موعدك!",
                    Success = false,
                    AlternativeSlots = null
                };
            }

            var oldDate = appintment.appointmentDate;
            var oldTimeSlot = appintment.timeSlot;

            appintment.appointmentDate = request.date;
            appintment.timeSlot = request.timeSlot;
            appintment.RescheduleCount++;
            appintment.ReminderSent = false;
            appintment.updateAt = DateTime.UtcNow;

            await db.Notifications.AddAsync(new Notification
            {
                UserId = patient.userId!.Value,
                IsRead = false,
                CreatedAt = DateTime.UtcNow,
                Message = "تم اعادة جدولة موعدك بنجاح.",
                Type = NotificationType.Appointment
            });


            var auditEntry = auditLog.Build("RescheduleAppointment", "Appointment", appintment.Id,
                oldValue: new { date = oldDate, timeSlot = oldTimeSlot },
                newValue: new { date = request.date, timeSlot = request.timeSlot });

            if (auditEntry != null)
                db.AuditLogs.Add(auditEntry);

            await db.SaveChangesAsync();

            return new BookAppointmentRespesponse
            {
                Message = "تم اعادة جدولة موعدك بنجاح.",
                Success = true,
                AlternativeSlots = null
            };
        }

        public async Task<AppointmentResponseDto> GetPatientAppointmentAsync(int centerId, int userId, int appointmentId,int? subPatientId)
        {
            var center = await sharedDbContext.MedicalCenters
                .Where(c => c.Id == centerId && c.CenterStatus == CenterStatus.Active)
                .FirstOrDefaultAsync();

            if (center == null)
                throw new BusinessException("Center.NotFound");

            using var db = contextFactory.CreateForCenter(centerId);

            var patient = await db.Patients
                .Include(u => u.user)
                .FirstOrDefaultAsync(u => u.userId == userId
                                     && u.user.isActive);

            if (patient == null)
                throw new BusinessException("Patient.NotFound");

            Patient actingPatient = patient;

            if (subPatientId.HasValue)
            {
                var subPatient = await db.Patients
                    .FirstOrDefaultAsync(s => s.ParentPatientId == actingPatient.patientId
                                        && s.patientId == subPatientId);

                if (subPatient == null)
                    throw new BusinessException("SubPatient.NotFound");

                actingPatient = subPatient;
            }

            var appointment = await db.Appointments
                .Where(a => a.Id == appointmentId
                       && a.patientId == actingPatient.patientId)
                .Select(a => new AppointmentResponseDto
                {
                    AppointmentId = a.Id,
                    PatientId = a.patientId,
                    PatientName = actingPatient.userId != null
                        ? actingPatient.user.firstName + " " + actingPatient.user.lastName
                        : actingPatient.FirstName + " " + actingPatient.LastName,
                    DoctorId = a.doctorId,
                    DoctorName = a.Doctor.user.firstName + " " + a.Doctor.user.lastName,
                    TimeSlot = a.timeSlot,
                    CheckInTime = a.CheckInTime,
                    CheckOutTime = a.CheckOutTime,
                    IsFollowUp = a.IsFollowUp,
                    ActualStart = a.actualStartTime,
                    ActualEnd = a.actualEndTime,
                    AppointmentStatus = a.appointmentStatus.ToString()
                })
                .FirstOrDefaultAsync();

            if (appointment == null)
                throw new BusinessException("Appointment.NotFound");

            return appointment;
        }
    }

}
