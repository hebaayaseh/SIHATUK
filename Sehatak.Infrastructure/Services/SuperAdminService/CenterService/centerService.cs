using Microsoft.EntityFrameworkCore;
using Sehatak.Application.Common;
using Sehatak.Application.DTOs.CentersDto;
using Sehatak.Application.DTOs.CreateCenterRequestDto;
using Sehatak.Application.DTOs.Exceptions;
using Sehatak.Application.Interfaces.IEmail;
using Sehatak.Application.Interfaces.MedicalCenter;
using Sehatak.Domain.Entities.SharedEntities;
using Sehatak.Domain.Entities.TenantEntities;
using Sehatak.Domain.Enums;
using Sehatak.Domain.Enums.SharedEnums;
using Sehatak.Infrastructure.Data;
using System.Security.Cryptography;
using Sehatak.Infrastructure.Storage;

namespace Sehatak.Infrastructure.Services.SuperAdminService.CenterService
{
    public partial class centerService : ICenter
    {
        private readonly SharedDbContext sharedDbContext;
        private readonly TenantDbContextFactory tenantDbContextFactory;
        private readonly IEmailService _emailService;
        public centerService(SharedDbContext sharedDbContext, TenantDbContextFactory tenantDbContextFactory, IEmailService _emailService)
        {
            this.sharedDbContext = sharedDbContext;
            this.tenantDbContextFactory = tenantDbContextFactory;
            this._emailService = _emailService;
        }

        public async Task<CenterResponseDto> CreateCenterAsync(createCenterRequestDto request)
        {
            var plan = await sharedDbContext.SubscriptionPlans.FindAsync(request.PlanId);
            if (plan == null || !plan.IsActive) throw new BusinessException("Subscription.PlanNotFound");

            var center = new MedicalCenter
            {
                Name = request.Name,
                Phone = request.Phone,
                Address = request.Address,
                RequiresPrepayment = request.RequiresPrepayment,
                PrepaymentAmount = request.PrepaymentAmount,
                RefundPolicyHours = request.RefundPolicyHours,
                PartialRefundPercent = request.PartialRefundPercent,
                CenterStatus = CenterStatus.Pending,
                CreatedAt = DateTime.UtcNow
            };
            if (request.AdminWhatsappNumber != null)
            {
                center.AdminWhatsappNumber = request.AdminWhatsappNumber;
            }
            if (request.AddedBySuperAdminId != null)
            {
                center.AddedBySuperAdminId = request.AddedBySuperAdminId;
            }

            if (request.AdminEmail != null)
            {
                center.AdminEmail = request.AdminEmail;
            }
            if (request.Logo != null)
            {
                var extension = Path.GetExtension(request.Logo.FileName).ToLower();
                if (!new[] { ".jpg", ".jpeg", ".png" }.Contains(extension))
                    throw new BusinessException("Validation.InvalidFileType");
                if (request.Logo.Length > 5 * 1024 * 1024)
                    throw new BusinessException("Validation.FileTooLarge");

                center.LogoUrl = await UploadStorage.SaveAsync(request.Logo, "profileImage");
            }
            // name of domain
            var centerUrl = $"{GenerateSlug(request.Name)}.sehatak.com";
            var urlExists = await sharedDbContext.MedicalCenters
              .AnyAsync(c => c.UniqueUrl == centerUrl);
            if (urlExists)
                throw new BusinessException("Center.UniqueUrlExists");

            center.UniqueUrl = centerUrl;

            await sharedDbContext.MedicalCenters.AddAsync(center);
            await sharedDbContext.SaveChangesAsync();

            var subscription = new CenterSubscription
            {
                CenterId = center.Id,
                PlanId = plan.Id,
                StartDate = ClinicClock.Today,
                EndDate = ClinicClock.Today.AddDays(plan.DurationDays),
                Status = SubscriptionStatus.Active,
                AmountPaid = plan.Price
            };

            await sharedDbContext.CenterSubscriptions.AddAsync(subscription);


            var planFeatures = await sharedDbContext.PlanFeatures.Where(p => p.PlanId == request.PlanId).ToListAsync();
            foreach (var pf in planFeatures)
            {
                await sharedDbContext.CenterFeatures.AddAsync(new CenterFeature
                {
                    CenterId = center.Id,
                    FeatureId = pf.FeatureId,
                    IsEnabled = true
                });
            }

            var newCenterId = center.Id;
            try
            {
                await tenantDbContextFactory.CreateTenantDatabaseAsync(newCenterId);
            }
            catch
            {
                sharedDbContext.ChangeTracker.Clear();
                await sharedDbContext.MedicalCenters.Where(c => c.Id == newCenterId).ExecuteDeleteAsync();
                throw;
            }

            center.CenterStatus = CenterStatus.Active;
            await sharedDbContext.SaveChangesAsync();

            var enabledFeatureNames = await sharedDbContext.CenterFeatures
                .Where(c => c.CenterId == center.Id)
                .Include(c => c.Feature)
                .Select(c => c.Feature.NameOfFeature)
                .ToListAsync();

            return new CenterResponseDto
            {
                Id = center.Id,
                Name = center.Name,
                UniqueUrl = CenterLinks.StaffLogin(center.Id),
                Status = center.CenterStatus.ToString(),
                EnabledFeatures = enabledFeatureNames
            };

        }
        public string GenerateSlug(string name)
        {
            return System.Text.RegularExpressions.Regex.Replace(name.Trim().ToLower(), @"\s+", "-");
        }

        public async Task<CreateAdminResponseDto> CreateAdminAsync(int centerId, CreateAdminRequestDto request)
        {
            var center = await sharedDbContext.MedicalCenters
                .FindAsync(centerId);

            if (center == null)
                throw new BusinessException("Center.NotFound");

            using var db = tenantDbContextFactory.CreateForCenter(centerId);

            var emailExists = await db.Users.AnyAsync(u => u.email == request.Email);
            if (emailExists)
                throw new BusinessException("Auth.EmailExists");

            var phoneExists = await db.Users.AnyAsync(u => u.phoneNumber == request.PhoneNumber);
            if (phoneExists)
                throw new BusinessException("Auth.PhoneExists");

            var tempPassword = GenerateTempPassword();

            var admin = new User
            {
                firstName = request.FirstName,
                lastName = request.LastName,
                address = request.Address,
                city = request.City,
                phoneNumber = request.PhoneNumber,
                email = request.Email,
                passwordHash = BCrypt.Net.BCrypt.HashPassword(tempPassword),
                role = userRole.Admin,
                isActive = true,
                createdAt = DateTime.UtcNow
            };
            await db.Users.AddAsync(admin);
            await db.SaveChangesAsync();

            try
            {
                await _emailService.SendTempPasswordAsync(
                  request.Email, name: $"{request.FirstName} {request.LastName}", tempPassword, center.Name,
                  CenterLinks.StaffLogin(centerId));
            }
            catch
            {
                db.Users.Remove(admin);
                await db.SaveChangesAsync();
                throw;
            }

            return new CreateAdminResponseDto
            {
                UserId = admin.Id,
                FullName = $"{admin.firstName} {admin.lastName}",
                Email = admin.email!,
                Message = "تم إنشاء حساب الأدمن وإرسال كلمة السر المؤقتة بالإيميل."
            };
        }
        private string GenerateTempPassword()
        {
            const string chars = "ABCDEFGHJKMNPQRSTUVWXYZabcdefghjkmnpqrstuvwxyz23456789";
            return new string(RandomNumberGenerator.GetItems<char>(chars, 10));
        }

        public async Task<SpasificCenterResponseDto> GetSpasificCenterById(int centerId)
        {
            var center = await sharedDbContext.MedicalCenters
                .FirstOrDefaultAsync(c => c.Id == centerId);
            if (center == null)
                throw new BusinessException("Center.NotFound");

            var subscription = await sharedDbContext.CenterSubscriptions
                .Include(c => c.Plan)
                .Where(c => c.CenterId == centerId)
                .OrderByDescending(c => c.Status == SubscriptionStatus.Active)
                .ThenByDescending(c => c.EndDate)
                .FirstOrDefaultAsync();

            var featureItems = await sharedDbContext.CenterFeatures
                .AsNoTracking()
                .Where(f => f.CenterId == centerId)
                .OrderBy(f => f.FeatureId)
                .Select(f => new CenterFeatureItemDto
                {
                    Id = f.FeatureId,
                    Name = f.Feature.NameOfFeature,
                    Description = f.Feature.Description,
                    IsEnabled = f.IsEnabled
                })
                .ToListAsync();

            var admins = new List<CenterAdminItemDto>();
            try
            {
                using var db = tenantDbContextFactory.CreateForCenter(centerId);
                var rows = await db.Users
                    .AsNoTracking()
                    .Where(u => u.role == userRole.Admin)
                    .OrderBy(u => u.Id)
                    .Select(u => new { u.Id, u.firstName, u.lastName, u.phoneNumber, u.email, u.isActive })
                    .ToListAsync();

                admins = rows.Select(u => new CenterAdminItemDto
                {
                    Id = u.Id,
                    Name = $"{u.firstName} {u.lastName}",
                    Phone = u.phoneNumber,
                    Email = u.email,
                    IsActive = u.isActive
                }).ToList();
            }
            catch (Exception)
            {
            }

            return new SpasificCenterResponseDto
            {
                Id = center.Id,
                Name = center.Name,
                UniqueUrl = CenterLinks.StaffLogin(center.Id),
                Phone = center.Phone,
                Address = center.Address,
                LogoUrl = center.LogoUrl,
                AddedBySuperAdminId = center.AddedBySuperAdminId,
                AdminWhatsappNumber = center.AdminWhatsappNumber,
                AdminEmail = center.AdminEmail,
                Status = center.CenterStatus,
                PlanName = subscription?.Plan.Name,
                FeatureNames = featureItems.Where(f => f.IsEnabled).Select(f => f.Name).ToList(),
                Features = featureItems,
                Admins = admins
            };

        }
        public async Task<Application.Common.PagedResult<ListOfCentersResponseDto>> GetListOfCenters(PagedRequest request, CenterStatus? status = null)
        {
            var query = sharedDbContext.MedicalCenters.AsQueryable();

            if (status.HasValue)
                query = query.Where(c => c.CenterStatus == status.Value);

            var projectedQuery = query
                .OrderByDescending(c => c.CreatedAt)
                .Select(c => new ListOfCentersResponseDto
                {
                    Id = c.Id,
                    Name = c.Name,
                    UniqueUrl = CenterLinks.StaffLogin(c.Id),
                    Phone = c.Phone,
                    Address = c.Address,
                    LogoUrl = c.LogoUrl,
                    AddedBySuperAdminId = c.AddedBySuperAdminId,
                    AdminWhatsappNumber = c.AdminWhatsappNumber,
                    Status = c.CenterStatus,
                });

            return await projectedQuery.ToPagedResultAsync(request.PageNumber, request.PageSize);
        }
        public async Task<bool> SuspendedCenter(int centerId)
        {
            var center = await sharedDbContext.MedicalCenters.FirstOrDefaultAsync(c => c.Id == centerId
            && c.CenterStatus == CenterStatus.Active);
            if (center == null)
                throw new BusinessException("Center.NotFound");

            var subscription = await sharedDbContext.CenterSubscriptions
                .FirstOrDefaultAsync(s => s.Center.Id == centerId
                && s.Status == SubscriptionStatus.Active);

            if (subscription == null)
                throw new BusinessException("Subscription.PlanNotFound");


            center.CenterStatus = CenterStatus.Suspended;
            subscription.Status = SubscriptionStatus.Cancelled;

            await sharedDbContext.SaveChangesAsync();
            return true;

        }
        public async Task<bool> ActiveCenter(int centerId)
        {
            var center = await sharedDbContext.MedicalCenters.FirstOrDefaultAsync(c => c.Id == centerId
                && c.CenterStatus == CenterStatus.Suspended);
            if (center == null)
                throw new BusinessException("Center.NotFound");

            var subscription = await sharedDbContext.CenterSubscriptions
                .Where(s => s.CenterId == centerId && s.Status == SubscriptionStatus.Cancelled)
                .OrderByDescending(s => s.EndDate)
                .FirstOrDefaultAsync();

            if (subscription == null)
                throw new BusinessException("Subscription.PlanNotFound");


            if (subscription.EndDate <= ClinicClock.Today)
                throw new BusinessException("Center.SubscriptionExpired");

            center.CenterStatus = CenterStatus.Active;
            subscription.Status = SubscriptionStatus.Active;
            await sharedDbContext.SaveChangesAsync();

            return true;
        }
    }
}
