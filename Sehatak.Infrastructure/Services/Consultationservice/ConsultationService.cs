using Microsoft.EntityFrameworkCore;
using Sehatak.Application.Common;
using Sehatak.Application.DTOs.ConsultationDto;
using Sehatak.Application.DTOs.Exceptions;
using Sehatak.Application.DTOs.PaymentDto;
using Sehatak.Application.Interfaces.AuditLog;
using Sehatak.Application.Interfaces.ConsultaionInterface;
using Sehatak.Domain.Entities.TenantEntities;
using Sehatak.Domain.Enums;
using Sehatak.Domain.Enums.PaymentEnums;
using Sehatak.Domain.Enums.SharedEnums;
using Sehatak.Infrastructure.Data;
using Sehatak.Infrastructure.Storage;

namespace Sehatak.Infrastructure.Services.Consultationservice
{
    public class ConsultationService : IConsultation
    {
        private readonly SharedDbContext sharedDbContext;
        private readonly TenantDbContextFactory contextFactory;
        private readonly IAuditLog auditLog;
        public ConsultationService(SharedDbContext sharedDbContext , TenantDbContextFactory contextFactory,IAuditLog auditLog)
        {
            this.sharedDbContext = sharedDbContext;
            this.contextFactory = contextFactory;
            this.auditLog = auditLog;
        }

        public async Task<string> CancelConsultaion(int centerId, int userId, int consultationId,int? subPatientId)
        {
            var center = await sharedDbContext.MedicalCenters
                .FirstOrDefaultAsync(c => c.Id == centerId
                                     && c.CenterStatus == CenterStatus.Active);

            if (center == null)
                throw new BusinessException("Center.NotFound");

            using var db = contextFactory.CreateForCenter(centerId);

            var patient = await db.Patients
                .Include(u => u.user)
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

            var consultation = await db.Consultations
                .Include(d=>d.Doctor)
                .ThenInclude(u=>u.user)
                .FirstOrDefaultAsync(c => c.Id == consultationId
                                     && c.PatientId == actingPatient.patientId);

            if (consultation == null)
                throw new BusinessException("Consultation.NotFound");

            if (consultation.Status != ConsultationStatus.Pending)
                throw new BusinessException("Consultation.CannotCancelAfterConfirmed");

            var oldValue = new
            {
                patient = userId,
                status = consultation.Status,
                doctor = consultation.DoctorId 
            };

            var hasPayment = await db.Payments
                .AnyAsync(p => p.ConsultationId == consultationId);

            if (hasPayment)
                throw new BusinessException("Consultation.CannotCancelAfterPaymentSubmitted");


            consultation.Status = ConsultationStatus.Cancelled;

            db.Notifications.Add(new Notification
            {
                UserId = patient.userId!.Value,
                Message = "تم إلغاء طلبك للاستشارة.",
                Type = NotificationType.Cancellation,
                IsRead = false,
                CreatedAt = DateTime.UtcNow,
                ConsultationId = consultation.Id,
                EventDate = consultation.ScheduledAt
            });

            db.Notifications.Add(new Notification
            {
                UserId = consultation.Doctor.user.Id,
                Message = "قام المريض بإلغاء طلب الاستشارة.",
                Type = NotificationType.Cancellation,
                IsRead = false,
                CreatedAt = DateTime.UtcNow,
                ConsultationId = consultation.Id,
                EventDate = consultation.ScheduledAt
            });

            var auditEntry =  auditLog.Build
                (
                action: "CancelConsultation",
                entityType: "Consultation",
                entityId: consultation.Id,
                oldValue : oldValue,
                newValue : new
                {
                    patientId = userId,
                    status = consultation.Status,
                });
            if (auditEntry != null)
                db.AuditLogs.Add(auditEntry);

            await db.SaveChangesAsync();

            return "تم الغاء الموعد بنجاح.";
        }

        public async Task<string> CompleteConsultation(int centerId, int userId, int consultationId)
        {
            var center = await sharedDbContext.MedicalCenters
                .FirstOrDefaultAsync(c => c.Id == centerId
                                     && c.CenterStatus == CenterStatus.Active);


            if (center == null)
                throw new BusinessException("Center.NotFound");

            using var db = contextFactory.CreateForCenter(centerId);

            var doctor = await db.Doctors
                .Include(u => u.user)
                .FirstOrDefaultAsync(d => d.userId == userId
                                    && d.user.isActive);

            if (doctor == null)
                throw new BusinessException("Doctor.NotFound");

            
            var consultation = await db.Consultations
                .Include(p => p.Patient)
                .ThenInclude(u => u.user)
                .FirstOrDefaultAsync(c => c.Id == consultationId
                                    && c.DoctorId == doctor.Id
                                    && c.Status == ConsultationStatus.Accepted);

            if (consultation == null)
                throw new BusinessException("Consultation.NotFound");
            var oldValue = new
            {
                patient = consultation.PatientId,
                status = consultation.Status,
                doctor = userId
            };

            consultation.Status = ConsultationStatus.Completed;

            db.Notifications.Add(new Notification
            {
                UserId = consultation.Patient.NotifiableUserId,
                IsRead = false,
                CreatedAt = DateTime.UtcNow,
                Message = "تم انهاء استشارتك , يمكنك مراجعة ملفك الطبي لمتابعة التفاصيل.",
                Type = NotificationType.Appointment,
                ConsultationId = consultation.Id,
                EventDate = consultation.ScheduledAt
            });

            var auditEntry =  auditLog.Build
                (
                action: "CompleteConsultation",
                entityType: "Consultation",
                entityId: consultation.Id,
                oldValue: oldValue,
                newValue: new
                {
                    doctorId = userId,
                    status = consultation.Status,
                });
            if (auditEntry != null)
                db.AuditLogs.Add(auditEntry);

            await db.SaveChangesAsync();

            return "تم انهاء الاستشارة بنجاح.";

        }

        public async Task<bool> ConfirmPaymentAsync(int centerId, int paymentId, int doctorId, string? videoLink)
        {
            var center = await sharedDbContext.MedicalCenters
                .FirstOrDefaultAsync(c => c.Id == centerId
                                     && c.CenterStatus == CenterStatus.Active);

            if (center == null)
                throw new BusinessException("Center.NotFound");

            using var db = contextFactory.CreateForCenter(centerId);

            var doctor = await db.Doctors
                .Include(u => u.user)
                .FirstOrDefaultAsync(d => d.userId == doctorId
                                     && d.user.isActive);

            if (doctor == null)
                throw new BusinessException("Doctor.NotFound");

            var payment = await db.Payments
                .Include(p => p.Patient)
                .Include(c => c.Consultation)
                .FirstOrDefaultAsync(p => p.Id == paymentId);

            if (payment == null)
                throw new BusinessException("Payment.NotFound");

            if (payment.Type != PaymentType.Consultation || payment.Consultation == null)
                throw new BusinessException("Consultation.NotFound");

            if (payment.Consultation.DoctorId != doctor.Id)
                throw new BusinessException("Auth.Forbidden");

            if (payment.RecordedByStaffId != null)
                throw new BusinessException("Payment.AlreadyConfirmed");

            if (payment.Status != PaymentStatus.Pending)
                throw new BusinessException("Payment.AlreadyProcessed");

            if (payment.Consultation.ScheduledAt == null)
                throw new BusinessException("Consultation.NotScheduledYet");


            var claimed = await db.Payments
             .Where(p => p.Id == paymentId
                    && p.Status == PaymentStatus.Pending
                    && p.RecordedByStaffId == null)
             .ExecuteUpdateAsync(s => s
             .SetProperty(p => p.Status, PaymentStatus.Paid)
             .SetProperty(p => p.RecordedByStaffId, doctor.user.Id));

            if (claimed == 0)
                throw new BusinessException("Payment.AlreadyProcessed");

            var patient = payment.Patient;

            payment.RecordedByStaffId = doctor.user.Id;
            payment.Consultation.Status = ConsultationStatus.Accepted;
            payment.Status = PaymentStatus.Paid;

            if (videoLink != null)
                payment.Consultation.VideoLink = videoLink;

            var linkText = payment.Consultation.VideoLink != null
                ? $" الاستشارة تتم هنا: {payment.Consultation.VideoLink}"
                : "";

            await db.Notifications.AddAsync(new Notification
            {
                UserId = patient.NotifiableUserId,
                Type = NotificationType.Appointment,
                IsRead = false,
                CreatedAt = DateTime.UtcNow,
                Message = $"تم تأكيد استشارتك عند الطبيب {doctor.user.firstName} {doctor.user.lastName} " +
                          $"في الموعد {payment.Consultation.ScheduledAt}.{linkText}",
                ConsultationId = payment.Consultation.Id,
                EventDate = payment.Consultation.ScheduledAt
            });


            var auditEntry =  auditLog.Build
                (
                action: "ConfirmPaymentConsultation",
                entityType: "Payment",
                entityId: payment.Id,
                newValue: new
                {
                    patientId = patient.userId,
                    doctorId = doctorId,
                    status = payment.Status,
                    videoLink = payment.Consultation.VideoLink,
                    date = payment.Consultation.ScheduledAt
                });

            if (auditEntry != null)
                db.AuditLogs.Add(auditEntry);

            await db.SaveChangesAsync();

            return true;
        }

        public async Task<string> ConsultationRecordPayment(int centerId, int consultationId, int userId , PaymentRequestDto request,int? subPatientId)
        {
            var center = await sharedDbContext.MedicalCenters
                .FirstOrDefaultAsync(c => c.Id == centerId
                                     && c.CenterStatus == CenterStatus.Active);
            if (center == null)
                throw new BusinessException("Center.NotFound");

            using var db = contextFactory.CreateForCenter(centerId);

            var patient = await db.Patients
                .Include(u => u.user)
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


            var consultaion = await db.Consultations
               .Include(p => p.Patient)
               .FirstOrDefaultAsync(c => c.Id == consultationId
                                    && c.PatientId == actingPatient.patientId
                                    && c.Status == ConsultationStatus.Pending
                                    && c.ScheduledAt != null);   

            if (consultaion == null)
                throw new BusinessException("Consultation.NotScheduledYet");

            var existingPayment = await db.Payments
              .FirstOrDefaultAsync(p => p.ConsultationId == consultationId);

            if (existingPayment != null && existingPayment.Status != PaymentStatus.Failed)
                throw new BusinessException("Payment.Exists");

            var servicePrice = await db.ServicePrices
              .FirstOrDefaultAsync(s => s.Type == ServiceType.ConsultationCost && s.IsActive);

            if (servicePrice == null)
                throw new BusinessException("ServicePrice.NotFound");

            string? receiptImageUrl = null;
            if (request.ReceiptImageUrl != null)
            {
                var allowedExtensions = new[] { ".jpg", ".jpeg", ".png", ".pdf" };
                var extension = Path.GetExtension(request.ReceiptImageUrl.FileName).ToLower();
                if (!allowedExtensions.Contains(extension))
                    throw new BusinessException("Validation.InvalidFileType");

                if (request.ReceiptImageUrl.Length > 5 * 1024 * 1024)
                    throw new BusinessException("Validation.FileTooLarge");

                receiptImageUrl = await UploadStorage.SaveAsync(request.ReceiptImageUrl, "receipts");
            }
            Payment payment;
            if (existingPayment != null)           
            {
                payment = existingPayment;
                payment.Amount = servicePrice.Price;
                payment.PaidAt = DateTime.UtcNow;
                payment.Method = request.Method;
                payment.ReferenceNumber = request.ReferenceNumber;
                payment.ReceiptImageUrl = receiptImageUrl;
                payment.Notes = request.Notes;
                payment.Status = PaymentStatus.Pending;
                payment.RecordedByStaffId = null;
            }
            else
            {
                payment = new Payment
                {
                    PatientId = actingPatient.patientId,
                    ConsultationId = consultationId,
                    ReceiptImageUrl = receiptImageUrl,
                    Amount = servicePrice.Price,
                    PaidAt = DateTime.UtcNow,
                    Method = request.Method,
                    Type = PaymentType.Consultation,
                    ReferenceNumber = request.ReferenceNumber,
                    Status = PaymentStatus.Pending,
                    Notes = request.Notes,
                    RecordedByStaffId = null,
                };
            }

            using var transaction = await db.Database.BeginTransactionAsync();

            if (existingPayment == null)
                await db.Payments.AddAsync(payment);

            await db.SaveChangesAsync();

            var auditEntry =  auditLog.Build
                (
                action: "ConsultaionRecorPayment",
                entityType: "Payment",
                entityId: payment.Id,
                newValue: new
                {
                    patientId = userId,
                    paiedAt = payment.PaidAt,
                    amount = payment.Amount,
                    method = payment.Method,
                    status = payment.Status,
                });

            if (auditEntry != null)
                db.AuditLogs.Add(auditEntry);

            await db.SaveChangesAsync();
            await transaction.CommitAsync();

            return "تم تقديم طلب الدفع بنجاح.";
        }

        public async Task<string> ConsultationRequest(int centerId, int doctorId, int userId,int? subPatientId)
        {
            var center = await sharedDbContext.MedicalCenters
                 .FirstOrDefaultAsync(c => c.Id == centerId
                                      && c.CenterStatus == CenterStatus.Active);
            if (center == null)
                throw new BusinessException("Center.NotFound");

            using var db = contextFactory.CreateForCenter(centerId);

            var doctor = await db.Doctors
                .Include(u => u.user)
                .Where(d => d.Id == doctorId
                       && d.user.isActive
                       && d.OnlineEnabled)
                .FirstOrDefaultAsync();

            if (doctor == null)
                throw new BusinessException("Doctor.NotFound");

            var patient = await db.Patients
                .Include(u => u.user)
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

            var hasPendingRequest = await db.Consultations
               .AnyAsync(c => c.DoctorId == doctorId
                         && c.PatientId == actingPatient.patientId
                         && c.Status == ConsultationStatus.Pending);

            if (hasPendingRequest)
                throw new BusinessException("Consultation.AlreadyRequested");

            var consultaion = new Consultation
            {
                DoctorId = doctor.Id,
                PatientId = actingPatient.patientId,
                Status = ConsultationStatus.Pending,
                
            };
            using var transaction = await db.Database.BeginTransactionAsync();
            await db.AddAsync(consultaion);

            await db.SaveChangesAsync();

            await db.Notifications
                .AddAsync(new Notification
                {
                    UserId = patient.userId!.Value,
                    Message = "تم ارسال طلب الاستشارة الى الطبيب , سيصلك الموعد من قبل الطبيب عند الموافقة على الطلب" ,
                    IsRead = false,
                    CreatedAt = DateTime.UtcNow,
                    Type = NotificationType.Appointment,
                    ConsultationId = consultaion.Id
                });

            var auditEntry = auditLog.Build
                (
                action: "ConsultaionRequest",
                entityType: "Consultaion",
                entityId: consultaion.Id,
                newValue: new
                {
                    patientId = userId,
                    requestAt = DateTime.UtcNow,
                    status = consultaion.Status,
                });
            if (auditEntry != null)
                db.AuditLogs.Add(auditEntry);

            await db.SaveChangesAsync();
            await transaction.CommitAsync();

            return "تم ارسال طلب الاستشارة الى الطبيب بانتظار موافقة الطبيب.";

        }

        public async Task<PagedResult<ConsultationResponseDto>> GetConsultationsScheduale(int centerId, int userId, PagedRequest request)
        {
            var center = await sharedDbContext.MedicalCenters
                .FirstOrDefaultAsync(c => c.Id == centerId
                                     && c.CenterStatus == CenterStatus.Active);
            if (center == null)
                throw new BusinessException("Center.NotFound");

            using var db = contextFactory.CreateForCenter(centerId);

            var doctor = await db.Doctors
                .Include(u => u.user)
                .FirstOrDefaultAsync(d => d.userId == userId
                                     && d.user.isActive);

            if (doctor == null)
                throw new BusinessException("Doctor.NotFound");

            var query =  db.Consultations
                .Where(c => c.DoctorId == doctor.Id
                       && c.Status == ConsultationStatus.Accepted)
                .OrderByDescending(c => c.ScheduledAt)
                .Select(n => new ConsultationResponseDto
                {
                    patientId = n.PatientId,
                    VideoLink = n.VideoLink,
                    ConsultationId = n.Id,
                    patientName = n.Patient.userId != null
                    ? n.Patient.user.firstName + " " + n.Patient.user.lastName
                    : n.Patient.FirstName + " " + n.Patient.LastName,
                    SchedualeDate = n.ScheduledAt 
                });

            return  await query.ToPagedResultAsync(request.PageNumber, request.PageSize);
        }

        public async Task<PagedResult<DoctorEnableResponse>> GetDoctorEnableConsultation(int centerId, PagedRequest request)
        {
            var center = await sharedDbContext.MedicalCenters
                .FirstOrDefaultAsync(c => c.Id == centerId
                                     && c.CenterStatus == CenterStatus.Active);
            if (center == null)
                throw new BusinessException("Center.NotFound");

            using var db = contextFactory.CreateForCenter(centerId);

            var amountPaid = await db.ServicePrices
                .FirstOrDefaultAsync(p=>p.Type == ServiceType.ConsultationCost && p.IsActive);


            var query =  db.Doctors
                .Where(d => d.user.isActive
                       && d.OnlineEnabled)
                .OrderBy(d => d.user.firstName)
                .Select(r => new DoctorEnableResponse {
                    doctorId = r.Id,
                    doctorName = $"{r.user.firstName} {r.user.lastName}",
                    Bio = r.Bio,
                    depatrmentName = r.department.Name,
                    Specialization = r.Specialization,
                    profileImage = r.user.ProfileImageUrl != null ? r.user.ProfileImageUrl :  null,
                    AmountPaid = amountPaid != null ? amountPaid.Price : (decimal?)null,
                });
                
            return await query.ToPagedResultAsync(request.PageNumber, request.PageSize);
        }

        public async Task<PagedResult<PaymentResponseDto>> GetPaymentPinding(int centerId, int userId, PagedRequest request)
        {
            var center = await sharedDbContext.MedicalCenters
                .FirstOrDefaultAsync(c => c.Id == centerId && c.CenterStatus == CenterStatus.Active);
            if (center == null)
                throw new BusinessException("Center.NotFound");

            using var db = contextFactory.CreateForCenter(centerId);

            var doctor = await db.Doctors
                .Include(u=>u.user)
                .FirstOrDefaultAsync(d => d.userId == userId 
                                     && d.user.isActive);

            if (doctor == null)
                throw new BusinessException("Doctor.NotFound");

            var query = db.Payments
                .Where(p => p.ConsultationId != null
                    && p.Consultation.DoctorId == doctor.Id
                    && p.Consultation.Status == ConsultationStatus.Pending
                    && p.Status == PaymentStatus.Pending)
                .OrderByDescending(p => p.PaidAt)
                .Select(n => new PaymentResponseDto
                {
                    Id = n.Id,
                    patientId = n.PatientId,
                    PatientName = n.Patient.userId != null
                    ? n.Patient.user.firstName + " " + n.Patient.user.lastName
                    : n.Patient.FirstName + " " + n.Patient.LastName,
                    PaidAt = n.PaidAt,
                    ReceiptImageUrl = n.ReceiptImageUrl,
                    ReferenceNumber = n.ReferenceNumber
                });
            return await query.ToPagedResultAsync(request.PageNumber, request.PageSize);
        }

        public async Task<PaymentResponseDto> GetPaymentPinding(int centerId, int userId, int paymentId)
        {
            var center = await sharedDbContext.MedicalCenters
                .FirstOrDefaultAsync(c => c.Id == centerId && c.CenterStatus == CenterStatus.Active);
            if (center == null)
                throw new BusinessException("Center.NotFound");

            using var db = contextFactory.CreateForCenter(centerId);

            var doctor = await db.Doctors
                .Include(d => d.user)
                .FirstOrDefaultAsync(d => d.userId == userId && d.user.isActive);

            if (doctor == null)
                throw new BusinessException("Doctor.NotFound");

            var payment = await db.Payments
                .Include(p => p.Consultation)
                .Include(p => p.Patient)
                .ThenInclude(x => x.user)
                .FirstOrDefaultAsync(p => p.Id == paymentId);

            if (payment == null)
                throw new BusinessException("Payment.NotFound");

            if (payment.Consultation == null)
                throw new BusinessException("Consultation.NotFound");

            if (payment.Consultation.DoctorId != doctor.Id)
                throw new BusinessException("Auth.Forbidden");

            if (payment.Consultation.Status != ConsultationStatus.Pending)
                throw new BusinessException("Consultation.NotPending");

            if (payment.Status != PaymentStatus.Pending)
                throw new BusinessException("Payment.AlreadyProcessed");

            return new PaymentResponseDto
            {
                Id = payment.Id,
                patientId = payment.PatientId,
                PatientName = payment.Patient.userId != null
                ? payment.Patient.user.firstName + " " + payment.Patient.user.lastName
                : payment.Patient.FirstName + " " + payment.Patient.LastName,   
                PaidAt = payment.PaidAt,
                ReceiptImageUrl = payment.ReceiptImageUrl,
                ReferenceNumber = payment.ReferenceNumber
            };
        }

        public async Task<string> RejectConsultationPaymentAsync(int centerId, int paymentId, int userId, string rejectionReason)
        {
            var center = await sharedDbContext.MedicalCenters
                .FirstOrDefaultAsync(c => c.Id == centerId
                         && c.CenterStatus == CenterStatus.Active);

            if (center == null)
                throw new BusinessException("Center.NotFound");

            using var db = contextFactory.CreateForCenter(centerId);

            var doctor = await db.Doctors
                .Include(u => u.user)
                .FirstOrDefaultAsync(d => d.userId == userId
                                     && d.user.isActive);

            if (doctor == null)
                throw new BusinessException("Doctor.NotFound");

            var payment = await db.Payments
               .Include(p => p.Patient)
               .Include(p => p.Consultation)
               .FirstOrDefaultAsync(p => p.Id == paymentId);

            if (payment == null)
                throw new BusinessException("Payment.NotFound");

            if (payment.Type != PaymentType.Consultation || payment.Consultation == null)
                throw new BusinessException("Consultation.NotFound");

            if (payment.Consultation.DoctorId != doctor.Id) 
                throw new BusinessException("Auth.Forbidden");

            if (payment.Status != PaymentStatus.Pending)
                throw new BusinessException("Payment.AlreadyProcessed");

            var claimed = await db.Payments
              .Where(p => p.Id == paymentId && p.Status == PaymentStatus.Pending)
              .ExecuteUpdateAsync(s => s
              .SetProperty(p => p.Status, PaymentStatus.Failed)
              .SetProperty(p => p.RecordedByStaffId, doctor.user.Id));

            if (claimed == 0)
                throw new BusinessException("Payment.AlreadyProcessed");

            payment.Status = PaymentStatus.Failed;
            payment.RecordedByStaffId = doctor.user.Id;
            payment.Notes = rejectionReason;

            await db.Notifications.AddAsync(new Notification
            {
                UserId = payment.Patient.NotifiableUserId,
                Type = NotificationType.Appointment,
                IsRead = false,
                CreatedAt = DateTime.UtcNow,
                Message = $"تم رفض إيصال الدفع، يرجى التأكد من البيانات وإعادة الإرسال." +
                $"السبب : {rejectionReason}",
                ConsultationId = payment.Consultation.Id,
                EventDate = payment.Consultation.ScheduledAt
            });

            var auditEntry = auditLog.Build
                (
                action: "RejectConsultationPayment",
                entityType: "Payment",
                entityId: payment.Id,
                newValue: new
                {
                    doctorId = userId,
                    paiedAt = payment.PaidAt,
                    amount = payment.Amount,
                    method = payment.Method,
                    status = payment.Status,
                    reason = rejectionReason
                });
            if (auditEntry != null)
                db.AuditLogs.Add(auditEntry);

            await db.SaveChangesAsync();

            return "تم رفض الدفعة.";
        }

        public async Task<string> RejectConsultationRequestAsync(int centerId, int consultationId, int userId, string rejectionReason)
        {
            var center = await sharedDbContext.MedicalCenters
                .FirstOrDefaultAsync(c => c.Id == centerId
                                     && c.CenterStatus == CenterStatus.Active);

            if (center == null)
                throw new BusinessException("Center.NotFound");

            using var db = contextFactory.CreateForCenter(centerId);

            var doctor = await db.Doctors
                .Include(u => u.user)
                .FirstOrDefaultAsync(d => d.userId == userId
                                     && d.user.isActive);

            if (doctor == null)
                throw new BusinessException("Doctor.NotFound");


            var consultation = await db.Consultations
                .Include(p=>p.Patient)
                .FirstOrDefaultAsync(c => c.Id == consultationId
                                    && c.DoctorId == doctor.Id
                                    && c.Status == ConsultationStatus.Pending);

            if (consultation == null)
                throw new BusinessException("Consultation.NotFound");

            consultation.Status = ConsultationStatus.Rejected;
            consultation.Notes = rejectionReason;

            await db.Notifications.AddAsync(new Notification
            {
                UserId = consultation.Patient.NotifiableUserId,
                Type = NotificationType.Appointment,
                IsRead = false,
                CreatedAt = DateTime.UtcNow,
                Message = "نأسف، تم رفض طلب الاستشارة من قبل الطبيب." +
                $"السبب : {rejectionReason}",
                ConsultationId = consultation.Id
            });

            var auditEntry = auditLog.Build
                (
                action: "RejectConsultationRequest",
                entityType: "Consultation",
                entityId: consultation.Id,
                newValue: new
                {
                    doctorId = userId,
                    status = consultation.Status,
                    reason = rejectionReason
                });
            if (auditEntry != null)
                db.AuditLogs.Add(auditEntry);

            await db.SaveChangesAsync();

            return "تم رفض طلب الاستشارة.";

        }

        public async Task<ConsultationResponse?> ViewConsultation(int centerId, int doctorId, int userId, int consultationId,int? subPatientId)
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
                .Include(u => u.user)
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

            return await db.Consultations
                .Where(c => c.DoctorId == doctor.Id
                                     && c.PatientId == actingPatient.patientId
                                     && c.Id == consultationId)
                .Select(p => new ConsultationResponse
                {
                    patientId = p.PatientId,
                    VideoLink=p.VideoLink,
                    ScheduledAt = p.ScheduledAt,
                    DoctorId = doctor.Id,
                    DoctorName = $"{doctor.user.firstName} {doctor.user.lastName}",
                    Id = p.Id,
                    Status = p.Status,
                    PaymentStatus = p.Payment != null ? p.Payment.Status : (PaymentStatus?)null,
                }).FirstOrDefaultAsync();

        }

        public async Task<PagedResult<ConsultationResponse>> ViewConsultations(int centerId, int userId ,  ConsultationStatus status, PagedRequest request,int? subPatientId)
        {
            var center = await sharedDbContext.MedicalCenters
                .FirstOrDefaultAsync(c => c.Id == centerId
                                     && c.CenterStatus == CenterStatus.Active);

            if (center == null)
                throw new BusinessException("Center.NotFound");

            using var db = contextFactory.CreateForCenter(centerId);

            var patient = await db.Patients
                .Include(u => u.user)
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

            var query =  db.Consultations
                .Where(c => c.PatientId == actingPatient.patientId
                       && c.Status == status)
                .OrderByDescending(c=>c.ScheduledAt)
                .Select(p => new ConsultationResponse
                {
                    Id = p.Id,
                    patientId = p.PatientId,
                    VideoLink = p.VideoLink,
                    ScheduledAt = p.ScheduledAt,
                    DoctorId = p.DoctorId,
                    DoctorName = $"{p.Doctor.user.firstName} {p.Doctor.user.lastName}",
                    Status = p.Status,
                    PaymentStatus = p.Payment != null ? p.Payment.Status : (PaymentStatus?)null,
                });

            return await query.ToPagedResultAsync(request.PageNumber, request.PageSize);

        }
        public async Task<string> DoctorScheduleConsultationAsync(int centerId, int userId, int consultationId, DateTime scheduledAt)
        {
            if (scheduledAt <= DateTime.UtcNow)
                throw new BusinessException("Date.Invalid");

            var center = await sharedDbContext.MedicalCenters
                .FirstOrDefaultAsync(c => c.Id == centerId
                                     && c.CenterStatus == CenterStatus.Active);

            if (center == null)
                throw new BusinessException("Center.NotFound");

            using var db = contextFactory.CreateForCenter(centerId);

            var doctor = await db.Doctors
                .Include(u => u.user)
                .FirstOrDefaultAsync(d => d.userId == userId
                                     && d.user.isActive);

            if (doctor == null)
                throw new BusinessException("Doctor.NotFound");

            var consultation = await db.Consultations
                .Include(p => p.Patient)
                .FirstOrDefaultAsync(c => c.Id == consultationId
                                     && c.DoctorId == doctor.Id
                                     && c.Status == ConsultationStatus.Pending);

            if (consultation == null)
                throw new BusinessException("Consultation.NotFound");

            if (consultation.ScheduledAt != null)
                throw new BusinessException("Consultation.AlreadyScheduled");

            consultation.ScheduledAt = scheduledAt;

            await db.Notifications.AddAsync(new Notification
            {
                UserId = consultation.Patient.NotifiableUserId,
                Type = NotificationType.Appointment,
                IsRead = false,
                CreatedAt = DateTime.UtcNow,
                Message = $"تم قبول طلب الاستشارة، الموعد المقترح بتاريخ {scheduledAt}. الرجاء إتمام الدفع لتأكيد الحجز.",
                ConsultationId = consultation.Id,
                EventDate = scheduledAt
            });


            var auditEntry = auditLog.Build
                (
                action: "DoctorScheduleConsultation",
                entityType: "Consultation",
                entityId: consultation.Id,
                newValue: new
                {
                    doctor = userId,
                    scheduledAt = consultation.ScheduledAt,
                    status = consultation.Status
                });
            if (auditEntry != null)
                db.AuditLogs.Add(auditEntry);

            await db.SaveChangesAsync();

            return "تم تحديد موعد الاستشارة، بانتظار الدفع من المريض.";
        }
    }
}
