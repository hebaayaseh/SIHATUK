using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Sehatak.Application.Common;
using Sehatak.Application.DTOs.DepartmentDto;
using Sehatak.Application.DTOs.Exceptions;
using Sehatak.Application.DTOs.StaffSignup;
using Sehatak.Application.Interfaces.AuditLog;
using Sehatak.Application.Interfaces.IEmail;
using Sehatak.Application.Interfaces.SignUp;
using Sehatak.Domain.Entities.TenantEntities;
using Sehatak.Domain.Enums;
using Sehatak.Domain.Enums.SharedEnums;
using Sehatak.Infrastructure.Data;
using Sehatak.Infrastructure.Security;
using System.Security.Cryptography;

namespace Sehatak.Infrastructure.Services.AddStaff
{
    public class StaffService : ISignup
    {
        private readonly SharedDbContext sharedDbContext;
        private readonly TenantDbContextFactory contextFactory;
        private readonly IEmailService emailService;
        private readonly IAuditLog auditLog;
        private readonly IMemoryCache? accountCache;

        public StaffService(SharedDbContext sharedDbContext, TenantDbContextFactory contextFactory, IEmailService emailService, IAuditLog auditLog,
            IMemoryCache? accountCache = null)
        {
            this.sharedDbContext = sharedDbContext;
            this.contextFactory = contextFactory;
            this.emailService = emailService;
            this.auditLog = auditLog;
            this.accountCache = accountCache;
        }

        public async Task<AddStafResponseDto> AddStafAsync(int userId, int centerId, AddStaffRequestDto request)
        {
            var center = await sharedDbContext.MedicalCenters
               .FirstOrDefaultAsync(c => c.Id == centerId
                                    && c.CenterStatus == CenterStatus.Active);

            if (center == null)
                throw new BusinessException("Center.NotFound");

            using var db = contextFactory.CreateForCenter(centerId);

            if (request.userRole == userRole.SuperAdmin || request.userRole == userRole.Patient || request.userRole == userRole.Doctor)
                throw new BusinessException("Auth.Forbidden");

            var admin = await db.Users
                .FirstOrDefaultAsync(a => a.Id == userId
                                     && a.isActive);
            if (admin == null)
                throw new BusinessException("Auth.Forbidden");


            var Staff = await db.Users
                .FirstOrDefaultAsync(e => e.email == request.email);

            if (Staff != null)
                throw new BusinessException("Auth.EmailExists");
            var tempPaswored = GenerateTempPassword();

            var newStaff = new User
            {
                firstName = request.FirstName,
                lastName = request.LastName,
                email = request.email,
                passwordHash = BCrypt.Net.BCrypt.HashPassword(tempPaswored),
                isActive = true,
                role = request.userRole,
                address = request.address,
                createdAt = DateTime.UtcNow,
                city = request.city,
            };
            if (request.phoneNumber != null)
            {
                newStaff.phoneNumber = request.phoneNumber;
            }
            if (request.ProfileImage != null)
            {
                var fileName = Guid.NewGuid() + Path.GetExtension(request.ProfileImage.FileName);
                var path = Path.Combine("wwwroot/uploads/profileImage", fileName);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                using (var stream = new FileStream(path, FileMode.Create))
                {
                    await request.ProfileImage.CopyToAsync(stream);
                }
                newStaff.ProfileImageUrl = $"/uploads/profileImage/{fileName}";
            }
            using var transaction = await db.Database.BeginTransactionAsync();
            try
            {
                await db.Users.AddAsync(newStaff);
                await db.SaveChangesAsync();

                // Audit: لا نسجل passwordHash أبداً
                var auditEntry = auditLog.Build(
                    action: "CreateStaff",
                    entityType: "User",
                    entityId: newStaff.Id,
                    newValue: new
                    {
                        newStaff.firstName,
                        newStaff.lastName,
                        newStaff.email,
                        role = newStaff.role.ToString(),
                        newStaff.phoneNumber,
                        newStaff.city,
                        newStaff.isActive
                    });
                if (auditEntry != null)
                    db.AuditLogs.Add(auditEntry);

                await db.SaveChangesAsync();

                // الإيميل قبل الـ Commit: إذا فشل، بيعمل Rollback ولا يبقى حساب ناقص
                await emailService.SendTempPasswordAsync(
                    request.email,
                    name: $"{request.FirstName} {request.LastName}",
                    tempPaswored,
                    center.Name);

                await transaction.CommitAsync();
            }
            catch (DbUpdateException ex) when (ex.InnerException is Microsoft.Data.SqlClient.SqlException { Number: 2601 or 2627 })
            {
                throw new BusinessException("Auth.EmailExists");
            }

            return new AddStafResponseDto
            {
                UserId = newStaff.Id,
                Email = newStaff.email,
                Message = "تم التسجيل، يرجى الانتباه لكلمة المرور وتغيريها في أقرب وقت."
            };
        }

        private string GenerateTempPassword()
        {
            const string chars = "ABCDEFGHJKMNPQRSTUVWXYZabcdefghjkmnpqrstuvwxyz23456789";
            return new string(RandomNumberGenerator.GetItems<char>(chars, 10));
        }

        public async Task<bool> ActiveStaffAsync(int centerId, RemoveStaffRequestDto request)
        {
            var center = await sharedDbContext.MedicalCenters
                .FirstOrDefaultAsync(c => c.Id == centerId 
                                     && c.CenterStatus == CenterStatus.Active);

            if (center == null)
                throw new BusinessException("Center.NotFound");

            using var db = contextFactory.CreateForCenter(centerId);
            var user = await db.Users
                .FirstOrDefaultAsync(u => u.Id == request.userId);

            if (user == null)
                throw new BusinessException("User.NotFound");

            if (user.role == userRole.Patient)
                throw new BusinessException("Auth.Forbidden");

            var oldIsActive = user.isActive;
            user.isActive = true;

            var auditEntry = auditLog.Build(
                action: "ActivateStaff",
                entityType: "User",
                entityId: user.Id,
                oldValue: new { isActive = oldIsActive },
                newValue: new { isActive = true });
            if (auditEntry != null)
                db.AuditLogs.Add(auditEntry);
            await db.SaveChangesAsync();
            AccountActiveCache.Evict(accountCache, centerId, user.Id);
            return true;
        }

        public async Task<bool> RemoveStaffAsync(int centerId, RemoveStaffRequestDto request)
        {
            var center = await sharedDbContext.MedicalCenters
                .FirstOrDefaultAsync(c => c.Id == centerId
                                     && c.CenterStatus == CenterStatus.Active);

            if (center == null)
                throw new BusinessException("Center.NotFound");

            using var db = contextFactory.CreateForCenter(centerId);
            var user = await db.Users
                .FirstOrDefaultAsync(u => u.Id == request.userId
                                     && u.isActive);

            if (user == null)
                throw new BusinessException("User.NotFound");

            if (user.role == userRole.Patient)
                throw new BusinessException("Auth.Forbidden");

            if (user.role == userRole.Admin && user.isActive &&
                 !await db.Users.AnyAsync(u => u.role == userRole.Admin && u.isActive && u.Id != user.Id))
                throw new BusinessException("Staff.LastAdmin");   

            var oldIsActive = user.isActive;
            user.isActive = false;
            

            var auditEntry = auditLog.Build(
                action: "DeactivateStaff",
                entityType: "User",
                entityId: user.Id,
                oldValue: new { isActive = oldIsActive },
                newValue: new { isActive = false });
            if (auditEntry != null)
                db.AuditLogs.Add(auditEntry);
            await db.SaveChangesAsync();
            await sharedDbContext.RefreshTokens
                .Where(t => t.UserId == user.Id 
                       && t.CenterId == centerId
                       && t.OwnerType == TokenOwnerType.TenantUser && !t.IsRevoked)
                .ExecuteUpdateAsync(s => s.SetProperty(t => t.IsRevoked, true));

            AccountActiveCache.Evict(accountCache, centerId, user.Id);

            return true;
        }
    }
}