using FirebaseAdmin;
using FluentValidation.AspNetCore;
using Google.Apis.Auth.OAuth2;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.IdentityModel.Tokens;
using Sehatak.API.Controllers.ConfirmPaymentController;
using Sehatak.API.Hubs;
using Sehatak.API.Middleware;
using Sehatak.API.Validation;
using Sehatak.Application.Interfaces.AddDoctorDailyHours;
using Sehatak.Application.Interfaces.ApointmentInterface;
using Sehatak.Application.Interfaces.AuditLog;
using Sehatak.Application.Interfaces.AuthPatient;
using Sehatak.Application.Interfaces.CenterRegistrationRequest;
using Sehatak.Application.Interfaces.ChatInterface;
using Sehatak.Application.Interfaces.ConsultaionInterface;
using Sehatak.Application.Interfaces.DepartmentInterface;
using Sehatak.Application.Interfaces.Features;
using Sehatak.Application.Interfaces.GetSttafInterFace;
using Sehatak.Application.Interfaces.IAuth;
using Sehatak.Application.Interfaces.IBillPayment;
using Sehatak.Application.Interfaces.ICheckTime;
using Sehatak.Application.Interfaces.IConfirmPayment;
using Sehatak.Application.Interfaces.IDashBoard;
using Sehatak.Application.Interfaces.IDoctorRating;
using Sehatak.Application.Interfaces.IEmail;
using Sehatak.Application.Interfaces.IEmerngency;
using Sehatak.Application.Interfaces.IExpense;
using Sehatak.Application.Interfaces.IFeedback;
using Sehatak.Application.Interfaces.IFinancialReports;
using Sehatak.Application.Interfaces.IFinancialSummary;
using Sehatak.Application.Interfaces.IFollowUp;
using Sehatak.Application.Interfaces.ILab;
using Sehatak.Application.Interfaces.IMedicalRecord;
using Sehatak.Application.Interfaces.IMedicationReminder;
using Sehatak.Application.Interfaces.INotification;
using Sehatak.Application.Interfaces.IPatientCenter;
using Sehatak.Application.Interfaces.IProfileInterface;
using Sehatak.Application.Interfaces.IProfileInterface.ProfileAdmin;
using Sehatak.Application.Interfaces.IPushNotification;
using Sehatak.Application.Interfaces.ISalary;
using Sehatak.Application.Interfaces.IShiftSchedule;
using Sehatak.Application.Interfaces.IStaffAttendance;
using Sehatak.Application.Interfaces.ISubPatient;
using Sehatak.Application.Interfaces.ISubscriptionPaymentService;
using Sehatak.Application.Interfaces.IViewProfile;
using Sehatak.Application.Interfaces.MedicalCenter;
using Sehatak.Application.Interfaces.Plans;
using Sehatak.Application.Interfaces.RenewSubscription;
using Sehatak.Application.Interfaces.SearchDoctor;
using Sehatak.Application.Interfaces.ServicePriceInterface;
using Sehatak.Application.Interfaces.SignUp;
using Sehatak.Application.Interfaces.StaffLogin;
using Sehatak.Application.Interfaces.SuperAdminInterface;
using Sehatak.Application.Validators;
using Sehatak.Infrastructure.CalculateSlot;
using Sehatak.Infrastructure.Data;
using Sehatak.Infrastructure.Security;
using Sehatak.Infrastructure.Services;
using Sehatak.Infrastructure.Services.AddStaff;
using Sehatak.Infrastructure.Services.AppointmentService;
using Sehatak.Infrastructure.Services.AuditLogService;
using Sehatak.Infrastructure.Services.BillPaymentService;
using Sehatak.Infrastructure.Services.CheckTimeService;
using Sehatak.Infrastructure.Services.ConfirmPaymentService;
using Sehatak.Infrastructure.Services.Consultationservice;
using Sehatak.Infrastructure.Services.DashBoardService;
using Sehatak.Infrastructure.Services.DepartmentService;
using Sehatak.Infrastructure.Services.DoctorRatingService;
using Sehatak.Infrastructure.Services.EditProfileService;
using Sehatak.Infrastructure.Services.EmergencyService;
using Sehatak.Infrastructure.Services.ExpenseService;
using Sehatak.Infrastructure.Services.FeedbackService;
using Sehatak.Infrastructure.Services.FinancialReportServices;
using Sehatak.Infrastructure.Services.FinancialSummaryService;
using Sehatak.Infrastructure.Services.FollowUpService;
using Sehatak.Infrastructure.Services.GetStaff;
using Sehatak.Infrastructure.Services.LabService;
using Sehatak.Infrastructure.Services.MedicalRecordService;
using Sehatak.Infrastructure.Services.MedicationReminderService;
using Sehatak.Infrastructure.Services.NotificationService;
using Sehatak.Infrastructure.Services.PatientService.PatientProfile;
using Sehatak.Infrastructure.Services.PatientService.PatientRegisterAuth;
using Sehatak.Infrastructure.Services.PtientCenterService;
using Sehatak.Infrastructure.Services.PushNotificationService;
using Sehatak.Infrastructure.Services.SalaryServices;
using Sehatak.Infrastructure.Services.SearchDoctorService;
using Sehatak.Infrastructure.Services.ServicePriceService;
using Sehatak.Infrastructure.Services.ShiftService;
using Sehatak.Infrastructure.Services.StaffAttendanceService;
using Sehatak.Infrastructure.Services.StaffLogin;
using Sehatak.Infrastructure.Services.SuperAdminService.Background;
using Sehatak.Infrastructure.Services.SuperAdminService.CenterService;
using Sehatak.Infrastructure.Services.SuperAdminService.Features.FeatureService;
using Sehatak.Infrastructure.Services.SuperAdminService.Plans;
using Sehatak.Infrastructure.Services.SuperAdminService.SubscriptionPaymentService;
using Sehatak.Infrastructure.Services.SuperAdminService.SuperAdminAuth;
using Sehatak.Infrastructure.Services.SupPatientService;
using Sehatak.Infrastructure.Services.tokenService;
using Sehatak.Infrastructure.Services.ViewProfileService;
using Sehatak.Infrastructure.Storage;
using Serilog;
using System;
using System.Text;
using System.Threading.RateLimiting;

namespace Sehatak.API
{
    public class Program
    {
        public static void Main(string[] args)
        {
            var builder = WebApplication.CreateBuilder(args);
            if (args.Contains("--seed"))
            {
                Sehatak.API.Seeding.SeedRunner.RunAsync(args, builder.Configuration).GetAwaiter().GetResult();
                return;
            }
            var cld = builder.Configuration.GetSection("Cloudinary");
            if (!string.IsNullOrWhiteSpace(cld["CloudName"]))
                UploadStorage.Use(new CloudinaryUploadStore(cld["CloudName"]!, cld["ApiKey"]!, cld["ApiSecret"]!));

            // 0. SERILOG — أول شي قبل أي خدمة
            builder.Host.UseSerilog((context, services, configuration) => configuration
                .ReadFrom.Configuration(context.Configuration)
                .Enrich.FromLogContext()
                .WriteTo.Console()
                .WriteTo.File(
                    path: "Logs/log-.txt",
                    rollingInterval: RollingInterval.Day,
                    retainedFileCountLimit: 30,
                    outputTemplate: "{Timestamp:yyyy-MM-dd HH:mm:ss} [{Level:u3}] {Message:lj} {Properties:j}{NewLine}{Exception}"
                ));

            // 1. CONTROLLERS
            builder.Services.AddControllers(options =>
            {
                options.Filters.Add<Sehatak.API.Security.CenterAccessFilter>();
            })
            .AddJsonOptions(options =>
            {
                options.JsonSerializerOptions.Converters.Add(new System.Text.Json.Serialization.JsonStringEnumConverter());
            });

            // 1b. FLUENTVALIDATION
            builder.Services.AddSehatakValidators();
            builder.Services.AddFluentValidationAutoValidation();
            builder.Services.AddLocalizedValidationResponse();

            // 2. SWAGGER
            builder.Services.AddEndpointsApiExplorer();
            builder.Services.AddSwaggerGen(options =>
            {
                options.AddSecurityDefinition("Bearer", new Microsoft.OpenApi.Models.OpenApiSecurityScheme
                {
                    Name = "Authorization",
                    Type = Microsoft.OpenApi.Models.SecuritySchemeType.Http,
                    Scheme = "Bearer",
                    BearerFormat = "JWT",
                    In = Microsoft.OpenApi.Models.ParameterLocation.Header,
                    Description = "Enter your JWT token. Example: Bearer eyJhbGci..."
                });

                options.AddSecurityRequirement(new Microsoft.OpenApi.Models.OpenApiSecurityRequirement
                {
                    {
                        new Microsoft.OpenApi.Models.OpenApiSecurityScheme
                        {
                            Reference = new Microsoft.OpenApi.Models.OpenApiReference
                            {
                                Type = Microsoft.OpenApi.Models.ReferenceType.SecurityScheme,
                                Id   = "Bearer"
                            }
                        },
                        Array.Empty<string>()
                    }
                });
            });

            // 3. LOCALIZATION
            builder.Services.AddLocalization(options => options.ResourcesPath = "Resources");

            builder.Services.Configure<RequestLocalizationOptions>(options =>
            {
                var supportedCultures = new[] { "en", "ar" };
                options.SetDefaultCulture("en")
                       .AddSupportedCultures(supportedCultures)
                       .AddSupportedUICultures(supportedCultures);
            });

            // FirebaseApp
            var firebasePathSetting = builder.Configuration["Firebase:CredentialsPath"];
            var firebaseCredPath = string.IsNullOrWhiteSpace(firebasePathSetting)
                ? null
                : Path.Combine(builder.Environment.ContentRootPath, firebasePathSetting);

            if (FirebaseApp.DefaultInstance == null)
            {
                if (firebaseCredPath != null && File.Exists(firebaseCredPath))
                {
                    FirebaseApp.Create(new AppOptions
                    {
                        Credential = CredentialFactory
                            .FromFile<ServiceAccountCredential>(firebaseCredPath)
                            .ToGoogleCredential()
                    });
                }
                else
                {
                    // الإشعارات بتتعطل بس (FcmPushService بيرجع false لما DefaultInstance = null)
                    Console.WriteLine("Firebase credentials not found; push notifications are disabled.");
                }
            }

            // 4. SHARED DATABASE
            builder.Services.AddDbContext<SharedDbContext>(options =>
                options.UseSqlServer(
                    builder.Configuration.GetConnectionString("SharedDb")
                )
            );

            // 5. TENANT DATABASE
            builder.Services.AddHttpContextAccessor(); // بيبني TenantDbContext لمركز معين، يدوياً
            builder.Services.AddScoped<TenantDbContextAccessor>();     // بيجيب TenantDbContext للمركز الحالي من JWT


            // 6. SIGNALR
            builder.Services.AddSignalR();
            builder.Services.AddSingleton<Microsoft.AspNetCore.SignalR.IUserIdProvider, Sehatak.API.Hubs.CenterUserIdProvider>();
            // 7. CORS
            var allowedOrigins = builder.Configuration
                .GetSection("Cors:AllowedOrigins")
                .Get<string[]>() ?? [];

            builder.Services.AddCors(options =>
            {
                options.AddPolicy("SehatakPolicy", policy =>
                {
                    policy.WithOrigins(allowedOrigins)
                          .AllowAnyHeader()
                          .AllowAnyMethod()
                          .AllowCredentials();
                });
            });

            // 8. RATE LIMITING
            var loginPermitLimit = builder.Configuration.GetValue<int>("RateLimiting:LoginPermitLimit");
            var loginWindowSeconds = builder.Configuration.GetValue<int>("RateLimiting:LoginWindowSeconds");
            var generalPermitLimit = builder.Configuration.GetValue<int>("RateLimiting:GeneralPermitLimit");
            var generalWindowSeconds = builder.Configuration.GetValue<int>("RateLimiting:GeneralWindowSeconds");

            builder.Services.AddRateLimiter(options =>
            {
                options.AddPolicy("LoginPolicy", httpContext =>
                    RateLimitPartition.GetFixedWindowLimiter(
                        partitionKey: httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                        factory: _ => new FixedWindowRateLimiterOptions
                        {
                            PermitLimit = loginPermitLimit,
                            Window = TimeSpan.FromSeconds(loginWindowSeconds),
                            QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
                            QueueLimit = 0
                        }));

                options.AddPolicy("GeneralPolicy", httpContext =>
                    RateLimitPartition.GetFixedWindowLimiter(
                        partitionKey: httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                        factory: _ => new FixedWindowRateLimiterOptions
                        {
                            PermitLimit = generalPermitLimit,
                            Window = TimeSpan.FromSeconds(generalWindowSeconds),
                            QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
                            QueueLimit = 0
                        }));

                options.OnRejected = async (context, cancellationToken) =>
                {
                    context.HttpContext.Response.StatusCode = 429;
                    await context.HttpContext.Response.WriteAsJsonAsync(new
                    {
                        status = 429,
                        message = "Too many requests. Please slow down and try again later."
                    }, cancellationToken);
                };
            });


            // 9. JWT AUTHENTICATION
            var jwtKey = builder.Configuration["Jwt:SecretKey"]!;
            var jwtIssuer = builder.Configuration["Jwt:Issuer"]!;
            var jwtAudience = builder.Configuration["Jwt:Audience"]!;

            builder.Services.AddAuthentication(options =>
            {
                options.DefaultAuthenticateScheme = JwtBearerDefaults.AuthenticationScheme;
                options.DefaultChallengeScheme = JwtBearerDefaults.AuthenticationScheme;
            })
            .AddJwtBearer(options =>
            {
                options.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidateIssuerSigningKey = true,
                    IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtKey)),
                    ValidateIssuer = true,
                    ValidIssuer = jwtIssuer,
                    ValidateAudience = true,
                    ValidAudience = jwtAudience,
                    ValidateLifetime = true,
                    ClockSkew = TimeSpan.FromSeconds(30),
                    NameClaimType = System.Security.Claims.ClaimTypes.NameIdentifier
                };

                options.Events = new JwtBearerEvents
                {
                    OnMessageReceived = context =>
                    {
                        var accessToken = context.Request.Query["access_token"];
                        var path = context.HttpContext.Request.Path;
                        if (!string.IsNullOrEmpty(accessToken) && path.StartsWithSegments("/hubs/chat"))
                        {
                            context.Token = accessToken;
                        }
                        return Task.CompletedTask;
                    },

                    OnChallenge = async context =>
                    {
                        context.HandleResponse();
                        context.Response.StatusCode = 401;
                        context.Response.ContentType = "application/json";
                        await context.Response.WriteAsJsonAsync(new
                        {
                            status = 401,
                            message = "Unauthorized. Please login first."
                        });
                    },
                    OnForbidden = async context =>
                    {
                        context.Response.StatusCode = 403;
                        context.Response.ContentType = "application/json";
                        await context.Response.WriteAsJsonAsync(new
                        {
                            status = 403,
                            message = "Forbidden. You do not have permission to access this resource."
                        });
                    },
                    OnTokenValidated = async context =>
                    {
                        var services = context.HttpContext.RequestServices;
                        var cfg = services.GetRequiredService<IConfiguration>();
                        if (!cfg.GetValue("Security:VerifyActiveAccount", true)) return;   // مطفي بتيستات الـ API الأخرى

                        var principal = context.Principal!;
                        var centerText = principal.FindFirst("CenterId")?.Value;
                        if (!int.TryParse(principal.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value, out var userId))
                        {
                            context.Fail("Invalid token.");
                            return;
                        }

                        var cache = services.GetRequiredService<Microsoft.Extensions.Caching.Memory.IMemoryCache>();
                        var key = Sehatak.Infrastructure.Security.AccountActiveCache.Key(centerText, userId);
                        if (!cache.TryGetValue(key, out bool active))
                        {
                            try
                            {
                                if (int.TryParse(centerText, out var centerId))
                                {
                                    await using var db = services.GetRequiredService<TenantDbContextFactory>().CreateForCenter(centerId);
                                    active = await db.Users.AsNoTracking().AnyAsync(u => u.Id == userId && u.isActive);
                                }
                                else
                                {
                                    var shared = services.GetRequiredService<SharedDbContext>();
                                    active = await shared.SuperAdmins.AsNoTracking().AnyAsync(s => s.Id == userId && s.IsActive);
                                }
                            }
                            catch { active = false; }          // ما قدرنا نتأكد: ما نفتح الباب

                            cache.Set(key, active, TimeSpan.FromSeconds(20));   // 0 = بدون كاش (استعلام لكل طلب)
                        }

                        if (!active) context.Fail("Account is deactivated.");
                    },
                };
            });

            // 10. AUTHORIZATION — ROLES
            builder.Services.AddAuthorization(options =>
            {
                options.AddPolicy("SuperAdminOnly", policy => policy.RequireRole("SuperAdmin"));
                options.AddPolicy("AdminOrAbove", policy => policy.RequireRole("SuperAdmin", "Admin"));
                options.AddPolicy("AdminOnly", policy => policy.RequireRole("Admin"));
                options.AddPolicy("MedicalStaff", policy => policy.RequireRole("Admin", "Doctor", "Receptionist", "LabTechnician", "Nurse", "GeneralDoctor"));
                options.AddPolicy("StaffShift", policy => policy.RequireRole("Receptionist", "LabTechnician", "Nurse", "GeneralDoctor"));
                options.AddPolicy("DoctorOnly", policy => policy.RequireRole("Doctor"));
                options.AddPolicy("ReceptionistOnly", policy => policy.RequireRole("Receptionist"));
                options.AddPolicy("PatientOnly", policy => policy.RequireRole("Patient"));
                options.AddPolicy("Emergency", policy => policy.RequireRole("Admin", "Receptionist"));
                options.AddPolicy("LabRequest", policy => policy.RequireRole("Doctor", "Receptionist", "LabTechnician"));
                options.AddPolicy("TechnicianOnly", policy => policy.RequireRole("LabTechnician"));
            });



            // 11. SERVICES
            builder.Services.AddSingleton<JwtTokenGenerator>();
            builder.Services.AddScoped<IAuditLog, AuditLogService>();
            builder.Services.AddScoped<TenantMigrationRunner>();
            builder.Services.AddScoped<ISuperAdminAuth, SuperAdminAuthService>();
            builder.Services.AddScoped<TenantDbContextFactory>();
            builder.Services.AddSingleton<Sehatak.API.Hubs.OnlineUserTracker>();

            builder.Services.AddScoped<IEmailService, EmailService>();
            builder.Services.AddScoped<IAuth, AuthService>();
            builder.Services.AddScoped<IFeature, featureService>();
            builder.Services.AddScoped<ICenter, centerService>();
            builder.Services.AddScoped<Sehatak.Application.Interfaces.ISuperAdminDashboard.ISuperAdminDashboard, Sehatak.Infrastructure.Services.SuperAdminService.DashboardService.SuperAdminDashboardService>();
            builder.Services.AddScoped<IRenewSubscription, RenewSubscriptionService>();
            builder.Services.AddScoped<IProfile, SuperAdminProfileService>();
            builder.Services.AddScoped<ISubscriptionPayment, SubscriptionPaymentService>();
            builder.Services.AddHostedService<SubscriptionActivationService>();
            builder.Services.AddHostedService<DelayMonitorJobs>();
            builder.Services.AddHostedService<MedicationReminderJob>();
            builder.Services.AddHostedService<AppointmentReminderJob>();
            builder.Services.AddScoped<IAdminBulkEmailService, AdminBulkEmailService>();
            builder.Services.AddScoped<IStaffLogin, StaffAuthService>();
            builder.Services.AddScoped<IFinancialReport, FinancialReportService>();
            builder.Services.AddScoped<ISuperAdminFinancialSummary, SuperAdminFinancialSummaryService>();
            builder.Services.AddScoped<ICenterRegistration, CenterRegistirationRequestService>();
            builder.Services.AddScoped<IDepartmentService, DepartmentsService>();
            builder.Services.AddScoped<IPlan, ListOfPlanService>();
            builder.Services.AddScoped<IGetpatientCenter, GetPatientCenterService>();
            builder.Services.AddScoped<IGetStaff, GetDoctorService>();
            builder.Services.AddScoped<ISignup, StaffService>();
            builder.Services.AddScoped<IprofileStaff, EditStaffService>();
            builder.Services.AddScoped<IProfilePatient, PatientProfileService>();
            builder.Services.AddScoped<IDoctorDailyHours, DoctorDailyHoursService>();
            builder.Services.AddMemoryCache();
            builder.Services.AddScoped<IServicePrice, ServicePriceService>();
            builder.Services.AddScoped<IFinancialReportAdmin, FinancialReportAdminService>();
            builder.Services.AddScoped<IChatHub, ChatHistoryService>();
            builder.Services.AddScoped<ITokenService, TokenService>();
            builder.Services.AddScoped<ISearchDoctor, searchDoctorService>();
            builder.Services.AddScoped<IAppointment, appointmentService>();
            builder.Services.AddScoped<GenerateTheoreticalSlots>();
            builder.Services.AddScoped<IConsultation, ConsultationService>();
            builder.Services.AddScoped<IShift, ShiftScheduleService>();
            builder.Services.AddScoped<IStaffAttendance, StaffAttendanceService>();
            builder.Services.AddScoped<IMedicalRecord, MedicalRecordService>();
            builder.Services.AddScoped<IApointmentDashBoard, AppointmentDashBoard>();
            builder.Services.AddScoped<IDoctorRating, DoctorRatingService>();
            builder.Services.AddScoped<ISubPatient, SubPatientService>();
            builder.Services.AddScoped<IFollowUp, FollowUpService>();
            builder.Services.AddScoped<IEmerngency, EmergencyService>();
            builder.Services.AddScoped<IViewProfile, ViewProfileService>();
            builder.Services.AddScoped<ILab, LabService>();
            builder.Services.AddScoped<INotification, NotificationService>();
            builder.Services.AddScoped<IConfirmPayment, ConfirmPaymentService>();
            builder.Services.AddScoped<ICheckTime, CheckTimeService>();
            builder.Services.AddScoped<IBillPayment, BillPaymentService>();
            builder.Services.AddScoped<IMedicationReminder, MedicationReminderService>();
            builder.Services.AddScoped<IExpense, ExpenseService>();
            builder.Services.AddScoped<IFinancialSummary, FinancialSummaryService>();
            builder.Services.AddScoped<SalaryService>();
            builder.Services.AddScoped<ISalary>(sp => sp.GetRequiredService<SalaryService>());
            builder.Services.AddSingleton<IPushNotification, FcmPushService>();
            builder.Services.AddScoped<IFeedback, FeedbackService>();

            builder.Services.Configure<ForwardedHeadersOptions>(o =>
            {
                o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
                o.KnownNetworks.Clear();
                o.KnownProxies.Clear();
            });

            var app = builder.Build();

            app.UseForwardedHeaders();

            // MIDDLEWARE PIPELINE                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                     

            app.UseMiddleware<ExceptionMiddleware>();

            // Swagger can be enabled explicitly for a deployment environment (e.g. Render)
            // by setting Swagger__Enabled=true. Keep it disabled by default in Production.
            if (app.Environment.IsDevelopment() || builder.Configuration.GetValue<bool>("Swagger:Enabled"))
            {
                app.UseSwagger();
                app.UseSwaggerUI(c =>
                {
                    c.SwaggerEndpoint("/swagger/v1/swagger.json", "Sehatak API v1");
                    c.RoutePrefix = string.Empty;
                });
            }


            app.UseHttpsRedirection();
            app.UseRequestLocalization();
            app.UseMiddleware<ExceptionMiddleware>();
            app.UseStaticFiles();
            app.UseRouting();
            app.UseCors("SehatakPolicy");
            app.UseRateLimiter();
            app.UseAuthentication();
            app.UseAuthorization();
            app.MapControllers();
            app.MapHub<ChatHubs>("/hubs/chat");
            app.Lifetime.ApplicationStopping.Register(() => Log.CloseAndFlush());
            app.MapGet("/health", () => Results.Ok("OK"));

            app.Run();
        }
    }
}
