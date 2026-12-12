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

            var query = db.Payments
                .Where(p => p.PatientId == actingPatient.patientId
                       && p.Type == PaymentType.Appointment)
                .Include(a=>a.Appointment)
                .OrderByDescending(p => p.PaidAt)
                .Select(a => new AppointmentBillPaymentResponseDto
                {
                    PaymentId = a.Id,
                    PatientId = actingPatient.patientId,
                    PatientName = actingPatient.userId!=null 
                    ? $"{actingPatient.user.firstName} {actingPatient.user.lastName}"
                    : $"{actingPatient.FirstName} {actingPatient.LastName}",
                    AppointmentId = a.AppointmentId,
                    BillPaymentStatus = a.Status.ToString(),
                    BillPaymentType = a.Type.ToString(),
                    Method = a.Method.ToString(),
                    PaidAt = a.PaidAt,
                    Items = a.Appointment.Items.Select(n=>new MedicalRecordItemResponseDto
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

            var query = db.Payments
                .Where(p => p.PatientId == actingPatient.patientId
                       && p.Type == PaymentType.Lab)
                .Include(a => a.LabRequest)
                .OrderByDescending(p => p.PaidAt)
                .Select(a => new LabBillPaymentResponseDto
                {
                    PaymentId = a.Id,
                    PatientId = actingPatient.patientId,
                    PatientName = actingPatient.userId != null
                    ? $"{actingPatient.user.firstName} {actingPatient.user.lastName}"
                    : $"{actingPatient.FirstName} {actingPatient.LastName}",
                    LabId = a.LabRequestId,
                    BillPaymentStatus = a.Status.ToString(),
                    BillPaymentType = a.Type.ToString(),
                    Method = a.Method.ToString(),
                    PaidAt = a.PaidAt,
                    Items = a.LabRequest.Items.Select(n => new LabItemResponseDto
                    {
                        ItemId = n.Id,
                        ServiceName = n.ServicePrice.ServiceName,
                        UnitPrice = n.UnitPrice,
                        ServicePriceId = n.ServicePriceId
                    }).ToList(),
                    Amount = a.Amount
                });

            return await query.ToPagedResultAsync(request.PageNumber, request.PageSize);
        }
    }
}
