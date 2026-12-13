using Microsoft.EntityFrameworkCore;
using Sehatak.Application.Common;
using Sehatak.Application.DTOs.BillPaymentDto;
using Sehatak.Application.DTOs.Exceptions;
using Sehatak.Application.DTOs.LabDto;
using Sehatak.Application.DTOs.MedicalRecordDto;
using Sehatak.Application.Interfaces.IBillPayment;
using Sehatak.Domain.Entities.TenantEntities;
using Sehatak.Domain.Enums;
using Sehatak.Domain.Enums.PaymentEnums;
using Sehatak.Domain.Enums.SharedEnums;
using Sehatak.Infrastructure.Data;

namespace Sehatak.Infrastructure.Services.BillPaymentService
{
    public class BillPaymentService : IBillPayment
    {
        private readonly SharedDbContext sharedDbContext;
        private readonly TenantDbContextFactory contextFactory;
        public BillPaymentService(SharedDbContext sharedDbContext, TenantDbContextFactory contextFactory)
        {
            this.sharedDbContext = sharedDbContext;
            this.contextFactory = contextFactory;
        }
        public async Task<PagedResult<AppointmentBillPaymentResponseDto>> AppointmentsBillPayment(int centerId, int userId,PagedRequest request,int? subPatientId)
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
                    .FirstOrDefaultAsync(s => s.ParentPatientId == actingPatient.patientId
                                        && s.patientId == subPatientId);

                if (subPatient == null)
                    throw new BusinessException("SubPatient.NotFoundOrNotOwned");

                actingPatient = subPatient;
            }

            var centerName = center.Name;
            var patientName = actingPatient.userId != null
                ? $"{actingPatient.user.firstName} {actingPatient.user.lastName}"
                : $"{actingPatient.FirstName} {actingPatient.LastName}";

            var query = db.Payments
                .Where(p => p.PatientId == actingPatient.patientId
                       && p.Type == PaymentType.Appointment)
                .OrderByDescending(p => p.PaidAt)
                .Select(a => new AppointmentBillPaymentResponseDto
                {
                    PaymentId = a.Id,
                    PatientId = actingPatient.patientId,
                    PatientName = patientName,
                    AppointmentId = a.AppointmentId,
                    DoctorName = a.Appointment != null
                        ? a.Appointment.Doctor.user.firstName + " " + a.Appointment.Doctor.user.lastName
                        : null,
                    DoctorId = a.Appointment != null ? a.Appointment.Doctor.Id : null,
                    DepartmentName = a.Appointment != null ? a.Appointment.Doctor.department.Name : null,
                    CenterName = centerName,
                    AppointmentDate = a.Appointment != null ? a.Appointment.appointmentDate : (DateOnly?)null,
                    TimeSlot = a.Appointment != null ? a.Appointment.timeSlot : null,
                    QueueNumber = a.Appointment != null ? a.Appointment.queueNumber : null,
                    AppointmentStatus = a.Appointment != null ? a.Appointment.appointmentStatus : (AppointmentStatus?)null,
                    IsFollowUp = a.Appointment != null && a.Appointment.IsFollowUp,
                    ConsultationCost = a.Appointment != null ? a.Appointment.ConsultationCost : 0m,
                    ItemsTotal = a.Appointment != null ? a.Appointment.ItemsTotal : 0m,
                    BillPaymentStatus = a.Status.ToString(),
                    BillPaymentType = a.Type.ToString(),
                    Method = a.Method.ToString(),
                    PaidAt = a.PaidAt,
                    BillDate = a.PaidAt,
                    Items = a.Appointment.Items.Select(n => new MedicalRecordItemResponseDto
                    {
                        Id = n.Id,
                        ServiceName = n.ServicePrice.ServiceName,
                        ServicePriceId = n.ServicePriceId,
                        Quantity = n.Quantity,
                        UnitPrice = n.UnitPrice,
                        TotalPrice = n.TotalPrice
                    }).ToList(),
                    Amount = a.Amount
                });

            return await query.ToPagedResultAsync(request.PageNumber, request.PageSize);
        }

        public async Task<PagedResult<ConsultationBillPaymentResponseDto>> ConsultationSBillPayment(int centerId, int userId, PagedRequest request, int? subPatientId)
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
                    .FirstOrDefaultAsync(s => s.ParentPatientId == actingPatient.patientId
                                        && s.patientId == subPatientId);

                if (subPatient == null)
                    throw new BusinessException("SubPatient.NotFoundOrNotOwned");

                actingPatient = subPatient;
            }

            var servicePrice = await db.ServicePrices
    .FirstOrDefaultAsync(s => s.Type == ServiceType.ConsultationCost && s.IsActive);

            var title = servicePrice?.ServiceName ?? "Online consultation";
            var centerName = center.Name;
            var patientName = actingPatient.userId != null
                ? $"{actingPatient.user.firstName} {actingPatient.user.lastName}"
                : $"{actingPatient.FirstName} {actingPatient.LastName}";

            // 1) فواتير فيها صف دفع (Pending / Paid / Failed / Refunded)
            var recorded = await db.Payments
                .Where(p => p.PatientId == actingPatient.patientId
                       && p.Type == PaymentType.Consultation)
                .Select(a => new ConsultationBillPaymentResponseDto
                {
                    PaymentId = a.Id,
                    PatientId = actingPatient.patientId,
                    PatientName = patientName,
                    ConsultationId = a.ConsultationId,
                    DoctorName = a.Consultation != null
                        ? a.Consultation.Doctor.user.firstName + " " + a.Consultation.Doctor.user.lastName
                        : null,
                    DoctorId = a.Consultation != null ? a.Consultation.DoctorId : null,
                    CenterName = centerName,
                    Title = title,
                    ConsultationStatus = a.Consultation != null ? a.Consultation.Status : (ConsultationStatus?)null,
                    BillPaymentStatus = a.Status == PaymentStatus.Pending
                        ? "PaymentRecorded"
                        : a.Status.ToString(),
                    BillPaymentType = a.Type.ToString(),
                    Method = a.Method.ToString(),
                    PaidAt = a.PaidAt,
                    BillDate = a.PaidAt,
                    Amount = a.Amount
                })
                .ToListAsync();

            // 2) استشارات الدكتور حدد لها موعد ولسا ما انسجل دفع إلها
            var unpaid = new List<ConsultationBillPaymentResponseDto>();
            if (servicePrice != null)
            {
                unpaid = await db.Consultations
                    .Where(c => c.PatientId == actingPatient.patientId
                           && c.Status == ConsultationStatus.Pending
                           && c.ScheduledAt != null
                           && !db.Payments.Any(p => p.ConsultationId == c.Id))
                    .Select(c => new ConsultationBillPaymentResponseDto
                    {
                        PaymentId = 0,
                        PatientId = actingPatient.patientId,
                        PatientName = patientName,
                        ConsultationId = c.Id,
                        DoctorName = c.Doctor.user.firstName + " " + c.Doctor.user.lastName,
                        CenterName = centerName,
                        Title = title,
                        ConsultationStatus = c.Status,
                        BillPaymentStatus = "Unpaid",
                        BillPaymentType = PaymentType.Consultation.ToString(),
                        Method = null,
                        PaidAt = null,
                        BillDate = c.ScheduledAt,
                        Amount = servicePrice.Price
                    })
                    .ToListAsync();
            }

            var all = recorded.Concat(unpaid)
                .OrderByDescending(b => b.BillDate)
                .ToList();

            return new PagedResult<ConsultationBillPaymentResponseDto>
            {
                Items = all.Skip((request.PageNumber - 1) * request.PageSize).Take(request.PageSize).ToList(),
                TotalCount = all.Count,
                PageNumber = request.PageNumber,
                PageSize = request.PageSize
            };
        }

        public async Task<PagedResult<LabBillPaymentResponseDto>> LabsBillPayment(int centerId, int userId, PagedRequest request, int? subPatientId)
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
                    .FirstOrDefaultAsync(s => s.ParentPatientId == actingPatient.patientId
                                        && s.patientId == subPatientId);

                if (subPatient == null)
                    throw new BusinessException("SubPatient.NotFoundOrNotOwned");

                actingPatient = subPatient;
            }

            var centerName = center.Name;
            var patientName = actingPatient.userId != null
                ? $"{actingPatient.user.firstName} {actingPatient.user.lastName}"
                : $"{actingPatient.FirstName} {actingPatient.LastName}";

            // 1) فواتير مدفوعة (فيها صف Payment)
            var recorded = await db.Payments
                .Where(p => p.PatientId == actingPatient.patientId
                       && p.Type == PaymentType.Lab)
                .Select(a => new LabBillPaymentResponseDto
                {
                    PaymentId = a.Id,
                    PatientId = actingPatient.patientId,
                    PatientName = patientName,
                    LabId = a.LabRequestId,
                    DoctorName = a.LabRequest != null && a.LabRequest.DoctorId != null
                        ? a.LabRequest.Doctor.user.firstName + " " + a.LabRequest.Doctor.user.lastName
                        : null,
                    DoctorId = a.LabRequest != null ? a.LabRequest.DoctorId : null,
                    CenterName = centerName,
                    LabStatus = a.LabRequest != null ? a.LabRequest.Status.ToString() : null,
                    RequestedAt = a.LabRequest != null ? a.LabRequest.RequstedAt : (DateTime?)null,
                    BillPaymentStatus = a.Status.ToString(),
                    BillPaymentType = a.Type.ToString(),
                    Method = a.Method.ToString(),
                    PaidAt = a.PaidAt,
                    BillDate = a.PaidAt,
                    Items = a.LabRequest.Items.Select(n => new LabItemResponseDto
                    {
                        ItemId = n.Id,
                        ServiceName = n.ServicePrice.ServiceName,
                        UnitPrice = n.UnitPrice,
                        ServicePriceId = n.ServicePriceId,
                        IsAvailable = n.IsAvailable
                    }).ToList(),
                    Amount = a.Amount
                })
                .ToListAsync();

            // 2) طلبات انسحبت عينتها ولسا ما انجمع دفعها عند الاستقبال
            var unpaid = await db.LabRequests
                .Where(l => l.PatientId == actingPatient.patientId
                       && l.Status == LabRequestStatus.Collected
                       && !db.Payments.Any(p => p.LabRequestId == l.Id))
                .Select(l => new LabBillPaymentResponseDto
                {
                    PaymentId = 0,
                    PatientId = actingPatient.patientId,
                    PatientName = patientName,
                    LabId = l.Id,
                    DoctorName = l.DoctorId != null
                        ? l.Doctor.user.firstName + " " + l.Doctor.user.lastName
                        : null,
                    DoctorId = l.DoctorId != null ? l.DoctorId : null,
                    CenterName = centerName,
                    LabStatus = l.Status.ToString(),
                    RequestedAt = l.RequstedAt,
                    BillPaymentStatus = "Unpaid",
                    BillPaymentType = PaymentType.Lab.ToString(),
                    Method = null,
                    PaidAt = null,
                    BillDate = l.RequstedAt,
                    Items = l.Items.Select(n => new LabItemResponseDto
                    {
                        ItemId = n.Id,
                        ServiceName = n.ServicePrice.ServiceName,
                        UnitPrice = n.UnitPrice,
                        ServicePriceId = n.ServicePriceId,
                        IsAvailable = n.IsAvailable
                    }).ToList(),
                    Amount = l.Items.Where(i => i.IsAvailable).Sum(i => i.UnitPrice)
                })
                .ToListAsync();

            var all = recorded.Concat(unpaid)
                .OrderByDescending(b => b.BillDate)
                .ToList();

            foreach (var b in all)
                b.Title = string.Join(", ", (b.Items ?? new()).Select(i => i.ServiceName));

            return new PagedResult<LabBillPaymentResponseDto>
            {
                Items = all.Skip((request.PageNumber - 1) * request.PageSize).Take(request.PageSize).ToList(),
                TotalCount = all.Count,
                PageNumber = request.PageNumber,
                PageSize = request.PageSize
            };
        }
    }
}
