using BSkyClone.Models;
using BSkyClone.Repositories;
using BSkyClone.Services;
using BSkyClone.Services.ML;
using BSkyClone.UnitOfWork;
using BSkyClone.Utilities;
using BSkyClone.Hubs;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Http.Features;
using System.Text;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection.Extensions;

var builder = WebApplication.CreateBuilder(args);

// Add services to the container.
builder.Services.AddControllers()
    .AddJsonOptions(options =>
    {
        options.JsonSerializerOptions.PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase;
        options.JsonSerializerOptions.DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull;
    });
builder.Services.AddHttpContextAccessor();

builder.Services.AddSignalR(options =>
{
    options.EnableDetailedErrors = true;
    options.HandshakeTimeout = TimeSpan.FromSeconds(30);
    options.KeepAliveInterval = TimeSpan.FromSeconds(15);
})
.AddJsonProtocol(options =>
{
    options.PayloadSerializerOptions.PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase;
    options.PayloadSerializerOptions.DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull;
})
.AddHubOptions<ChatHub>(options =>
{
    options.ClientTimeoutInterval = TimeSpan.FromSeconds(60);
});

builder.Services.AddMemoryCache();
builder.Services.AddRateLimiter(options =>
{
    // Return 429 Too Many Requests (not the default 503) so clients can distinguish
    // a rate limit from a real server outage and retry with appropriate backoff.
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;

    // 1. Auth Rate Limiter (Brute Force / Credential Stuffing Defense)
    options.AddFixedWindowLimiter("auth", opt =>
    {
        opt.PermitLimit = 5;
        opt.Window = TimeSpan.FromMinutes(1);
        opt.QueueLimit = 0;
    });

    // Alias "login" to auth policy for backward compatibility
    options.AddFixedWindowLimiter("login", opt =>
    {
        opt.PermitLimit = 5;
        opt.Window = TimeSpan.FromMinutes(1);
        opt.QueueLimit = 0;
    });

    // 2. Post Creation Rate Limiter (Spam Flooding Defense)
    options.AddFixedWindowLimiter("post_creation", opt =>
    {
        opt.PermitLimit = 15;
        opt.Window = TimeSpan.FromMinutes(1);
        opt.QueueLimit = 0;
    });

    // 3. Media Upload Rate Limiter (Bandwidth / Pipeline Defense)
    options.AddFixedWindowLimiter("media_upload", opt =>
    {
        opt.PermitLimit = 6;
        opt.Window = TimeSpan.FromMinutes(1);
        opt.QueueLimit = 0;
    });

    // 4. Global IP Sliding Window Limiter (Volumetric Scraping & API Flood Defense)
    options.GlobalLimiter = System.Threading.RateLimiting.PartitionedRateLimiter.Create<HttpContext, string>(httpContext =>
    {
        // Extract IP address from X-Forwarded-For or RemoteIpAddress
        var forwardedFor = httpContext.Request.Headers["X-Forwarded-For"].FirstOrDefault();
        var clientIp = !string.IsNullOrWhiteSpace(forwardedFor) 
            ? forwardedFor.Split(',')[0].Trim() 
            : httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown";

        return System.Threading.RateLimiting.RateLimitPartition.GetSlidingWindowLimiter(
            partitionKey: clientIp,
            factory: _ => new System.Threading.RateLimiting.SlidingWindowRateLimiterOptions
            {
                PermitLimit = 120, // 120 requests per minute
                Window = TimeSpan.FromMinutes(1),
                SegmentsPerWindow = 6,
                QueueLimit = 0
            }
        );
    });
});

// Configure Kestrel Server DDoS & Slowloris Defenses
builder.WebHost.ConfigureKestrel(options =>
{
    // Increase Max Upload Size (300MB for 10-minute video uploads)
    options.Limits.MaxRequestBodySize = 314572800; // 300 MB (300 * 1024 * 1024)

    // Slowloris Attack Defense: Drop connections sending request body data slower than 240 bytes/sec
    options.Limits.MinRequestBodyDataRate = new Microsoft.AspNetCore.Server.Kestrel.Core.MinDataRate(
        bytesPerSecond: 240, 
        gracePeriod: TimeSpan.FromSeconds(5)
    );

    // Drop connection if response download stalls below 240 bytes/sec
    options.Limits.MinResponseDataRate = new Microsoft.AspNetCore.Server.Kestrel.Core.MinDataRate(
        bytesPerSecond: 240, 
        gracePeriod: TimeSpan.FromSeconds(5)
    );

    // Socket Exhaustion Defense: Limit request header timeout to 10 seconds
    options.Limits.RequestHeadersTimeout = TimeSpan.FromSeconds(10);

    // Max concurrent connection limits
    options.Limits.MaxConcurrentConnections = 5000;
    options.Limits.MaxConcurrentUpgradedConnections = 1000;
});

builder.Services.Configure<FormOptions>(options =>
{
    options.MultipartBodyLengthLimit = 314572800; // 300 MB (300 * 1024 * 1024)
});

// Configure Forwarded Headers for Nginx SSL
builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    options.KnownNetworks.Clear();
    options.KnownProxies.Clear();
});

// Ensure WebRootPath is set
if (string.IsNullOrEmpty(builder.Environment.WebRootPath))
{
    builder.Environment.WebRootPath = Path.Combine(Directory.GetCurrentDirectory(), "wwwroot");
}
if (!Directory.Exists(builder.Environment.WebRootPath))
{
    Directory.CreateDirectory(builder.Environment.WebRootPath);
}

// CORS for Frontend
builder.Services.AddCors(options =>
{
    options.AddPolicy("AllowFrontend", policy =>
    {
        var allowedOrigins = builder.Configuration.GetSection("AllowedOrigins").Get<string[]>() 
            ?? new[] { "https://bskyclone.site", "https://www.bskyclone.site", "http://localhost:3000" };
            
        policy.WithOrigins(allowedOrigins)
              .AllowAnyMethod()
              .AllowAnyHeader()
              .AllowCredentials()
              .WithExposedHeaders("*");
    });
});

// Database
builder.Services.AddDbContext<BSkyDbContext>(options =>
    options.UseSqlServer(builder.Configuration.GetConnectionString("DefaultConnection"),
        sqlOptions => sqlOptions.EnableRetryOnFailure().CommandTimeout(300))
        .ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.RelationalEventId.PendingModelChangesWarning)));

// Enable detailed logging for database queries in development
if (builder.Environment.IsDevelopment())
{
    builder.Services.AddDbContext<BSkyDbContext>(options =>
        options.UseSqlServer(builder.Configuration.GetConnectionString("DefaultConnection"),
            sqlOptions => sqlOptions.EnableRetryOnFailure().CommandTimeout(300))
            .EnableSensitiveDataLogging()
            .EnableDetailedErrors()
            .ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.RelationalEventId.PendingModelChangesWarning)));
}

// Repository and Unit of Work
builder.Services.AddScoped<IUnitOfWork, UnitOfWork>();
builder.Services.AddScoped<IAuthService, AuthService>();
builder.Services.AddScoped<IUserService, UserService>();
builder.Services.AddScoped<IDraftService, DraftService>();
builder.Services.AddScoped<IPostService, PostService>();
builder.Services.AddScoped<IFeedService, FeedService>();
builder.Services.AddScoped<IChatService, ChatService>();
builder.Services.AddScoped<INotificationService, NotificationService>();
builder.Services.AddHttpClient(Microsoft.Extensions.Options.Options.DefaultName, client =>
{
    client.Timeout = TimeSpan.FromSeconds(30);
    client.DefaultRequestHeaders.Add("User-Agent", "BSkyClone/1.0");
    client.DefaultRequestHeaders.ConnectionClose = false;
})
.ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
{
    PooledConnectionLifetime = TimeSpan.FromMinutes(15),
    PooledConnectionIdleTimeout = TimeSpan.FromMinutes(5),
    MaxConnectionsPerServer = 100
});

// Dedicated Bluesky API client with circuit breaker
builder.Services.AddHttpClient("BlueskyClient", client =>
{
    client.Timeout = TimeSpan.FromSeconds(30);
    client.DefaultRequestHeaders.Add("User-Agent", "BSkyClone/1.0");
    client.DefaultRequestHeaders.ConnectionClose = false;
})
.ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
{
    PooledConnectionLifetime = TimeSpan.FromMinutes(15),
    PooledConnectionIdleTimeout = TimeSpan.FromMinutes(5),
    MaxConnectionsPerServer = 100
});
builder.Services.AddScoped<ILinkService, LinkService>();
builder.Services.AddScoped<IRecommendationService, RecommendationService>();
builder.Services.AddScoped<IAdminService, AdminService>();
builder.Services.AddScoped<IAccessLogService, AccessLogService>();
builder.Services.AddScoped<IListService, ListService>();
builder.Services.AddScoped<ListMigrationService>(); // Migration service for cleaning up remote user lists
builder.Services.AddScoped<ICacheService, CacheService>();
builder.Services.AddScoped<ICategorizationService, CategorizationService>();
builder.Services.AddScoped<ISearchService, ElasticSearchService>();
builder.Services.AddSingleton<TrendingService>();
builder.Services.AddSingleton<ITrendingService>(sp => sp.GetRequiredService<TrendingService>());
builder.Services.AddHostedService(sp => sp.GetRequiredService<TrendingService>());
builder.Services.AddSingleton<IMLModelService, MLModelService>();
builder.Services.AddSingleton<ThreadReplyCacheService>();

builder.Services.AddScoped<IFileService, FileService>();
builder.Services.AddScoped<ISupportRequestService, SupportRequestService>();
builder.Services.AddScoped<IRepoManager, RepoManager>();
builder.Services.AddScoped<IPlcService, PlcService>();
builder.Services.AddScoped<MstService>();
builder.Services.AddScoped<IDidResolver, DidResolverService>();
builder.Services.AddScoped<ICryptoService, CryptoService>();
builder.Services.AddScoped<IXrpcProxyService, XrpcProxyService>();
builder.Services.AddScoped<IChatProxyService, ChatProxyService>();
builder.Services.AddScoped<ILabelingService, LabelingService>();
builder.Services.AddScoped<IModerationInboxService, ModerationInboxService>();
builder.Services.AddSingleton<PerformanceMonitoringService>();
builder.Services.AddHostedService<FirehoseService>();
builder.Services.AddHostedService<DbCleanupService>();

// Redis Caching
if (builder.Environment.IsDevelopment())
{
    builder.Services.AddDistributedMemoryCache();
}
else
{
    builder.Services.AddStackExchangeRedisCache(options =>
    {
        var redisConn = builder.Configuration["Redis:ConnectionString"] ?? "localhost:6379";
        // [STABILITY] Prevent app from crashing or losing all session context if Redis is temporarily unreachable
        options.Configuration = $"{redisConn},abortConnect=false,keepAlive=60";
        options.InstanceName = "BSky_";
    });

    var primaryDistributedCache = builder.Services.LastOrDefault(d => d.ServiceType == typeof(IDistributedCache));
    if (primaryDistributedCache?.ImplementationType != null)
    {
        var primaryType = primaryDistributedCache.ImplementationType;
        builder.Services.AddSingleton(primaryType);
        builder.Services.Replace(ServiceDescriptor.Singleton<IDistributedCache>(sp =>
            new ResilientDistributedCache(
                (IDistributedCache)sp.GetRequiredService(primaryType),
                sp.GetRequiredService<IMemoryCache>(),
                sp.GetRequiredService<ILogger<ResilientDistributedCache>>())));
    }
}

// Elasticsearch
var esUri = new Uri(builder.Configuration["Elasticsearch:Uri"] ?? "http://elasticsearch:9200");
var esSettings = new Elastic.Clients.Elasticsearch.ElasticsearchClientSettings(esUri)
    .DefaultMappingFor<BSkyClone.Models.Post>(m => m.IndexName("posts"))
    .DefaultMappingFor<BSkyClone.Models.User>(m => m.IndexName("users"));

builder.Services.AddSingleton(new Elastic.Clients.Elasticsearch.ElasticsearchClient(esSettings));

// JWT Authentication
var jwtKey = builder.Configuration["Jwt:Key"] ?? builder.Configuration["JWT_KEY"] ?? "a_very_long_secret_key_that_is_at_least_32_chars_long_for_dev_only_";
var key = Encoding.ASCII.GetBytes(jwtKey);

builder.Services.AddAuthentication(x =>
{
    x.DefaultAuthenticateScheme = JwtBearerDefaults.AuthenticationScheme;
    x.DefaultChallengeScheme = JwtBearerDefaults.AuthenticationScheme;
})
.AddJwtBearer(x =>
{
    x.RequireHttpsMetadata = !builder.Environment.IsDevelopment();
    x.SaveToken = true;
    x.TokenValidationParameters = new TokenValidationParameters
    {
        ValidateIssuer = true,
        ValidateAudience = true,
        ValidateLifetime = true,
        ValidateIssuerSigningKey = true,
        ValidIssuer = builder.Configuration["Jwt:Issuer"],
        ValidAudience = builder.Configuration["Jwt:Audience"],
        IssuerSigningKey = new SymmetricSecurityKey(key),
        ClockSkew = TimeSpan.Zero
    };
    
    x.Events = new JwtBearerEvents
    {
        OnMessageReceived = context =>
        {
            var accessToken = context.Request.Query["access_token"];
            var path = context.HttpContext.Request.Path;
            if (!string.IsNullOrEmpty(accessToken) && 
                (path.StartsWithSegments("/hubs/chat") || path.StartsWithSegments("/hubs/posts")))
            {
                context.Token = accessToken;
            }
            else if (string.IsNullOrEmpty(context.Token) && context.Request.Cookies.TryGetValue("access_token", out var cookieToken))
            {
                context.Token = cookieToken;
            }
            return Task.CompletedTask;
        }
    };
});

// Swagger config for JWT
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(c =>
{
    c.SwaggerDoc("v1", new Microsoft.OpenApi.Models.OpenApiInfo { Title = "BSkyClone API", Version = "v1" });
    c.AddSecurityDefinition("Bearer", new Microsoft.OpenApi.Models.OpenApiSecurityScheme
    {
        Description = "JWT Authorization header using the Bearer scheme. Example: \"Authorization: Bearer {token}\"",
        Name = "Authorization",
        In = Microsoft.OpenApi.Models.ParameterLocation.Header,
        Type = Microsoft.OpenApi.Models.SecuritySchemeType.ApiKey,
        Scheme = "Bearer"
    });
    c.AddSecurityRequirement(new Microsoft.OpenApi.Models.OpenApiSecurityRequirement
    {
        {
            new Microsoft.OpenApi.Models.OpenApiSecurityScheme
            {
                Reference = new Microsoft.OpenApi.Models.OpenApiReference
                {
                    Type = Microsoft.OpenApi.Models.ReferenceType.SecurityScheme,
                    Id = "Bearer"
                }
            },
            Array.Empty<string>()
        }
    });
});

var app = builder.Build();

// Handle Forwarded Headers from Nginx
app.UseForwardedHeaders();

// Global Exception Handler to ensure JSON error responses
app.UseExceptionHandler(errorApp =>
{
    errorApp.Run(async context =>
    {
        context.Response.StatusCode = 500;
        context.Response.ContentType = "application/json";
        var exceptionHandlerPathFeature = context.Features.Get<Microsoft.AspNetCore.Diagnostics.IExceptionHandlerPathFeature>();
        var exception = exceptionHandlerPathFeature?.Error;
        
        var errorBody = new { 
            message = "Global Error: " + (exception?.Message ?? "Unknown Error"), 
            details = exception?.StackTrace,
            path = exceptionHandlerPathFeature?.Path
        };
        
        await context.Response.WriteAsJsonAsync(errorBody);
    });
});

app.UseMiddleware<BSkyClone.Middleware.RequestLoggingMiddleware>();

// Configure the HTTP request pipeline.
if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

app.UseHttpsRedirection();

app.UseWebSockets(); // Required for SignalR to not fallback to Long Polling

app.UseCors("AllowFrontend");
app.UseMiddleware<BSkyClone.Middleware.IpAbuseMitigationMiddleware>();
app.UseRateLimiter(); // Apply rate limiting middleware

// Configure static files
app.UseStaticFiles(new StaticFileOptions
{
    FileProvider = new Microsoft.Extensions.FileProviders.PhysicalFileProvider(app.Environment.WebRootPath),
    RequestPath = "",
    ServeUnknownFileTypes = false,
    OnPrepareResponse = ctx =>
    {
        // Add CORS headers for images
        ctx.Context.Response.Headers["Access-Control-Allow-Origin"] = "*";
    }
});

app.UseAuthentication();
app.UseMiddleware<BSkyClone.Middleware.BannedUserMiddleware>();
app.UseAuthorization();
app.UseMiddleware<BSkyClone.Middleware.GuestAccessLoggingMiddleware>();

app.UseMiddleware<BSkyClone.Middleware.XrpcMiddleware>();
app.MapControllers();
app.MapHub<BSkyClone.Hubs.ChatHub>("/hubs/chat");
app.MapHub<BSkyClone.Hubs.PostHub>("/hubs/posts");

// Diagnostic Endpoint
app.MapGet("/api/debug/ping", () => Results.Ok(new { status = "alive", time = DateTime.UtcNow }));

// Apply database migrations automatically
using (var scope = app.Services.CreateScope())
{
    var services = scope.ServiceProvider;
    try
    {
        var context = services.GetRequiredService<BSkyDbContext>();
        var logger = services.GetRequiredService<ILogger<Program>>();
        
        // Try to apply pending migrations with retry handling
        int maxRetries = 3;
        for (int attempt = 1; attempt <= maxRetries; attempt++)
        {
            try
            {
                context.Database.Migrate();
                logger.LogInformation("Database migrations applied successfully.");
                break;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Database migration attempt {Attempt}/{MaxRetries} failed.", attempt, maxRetries);
                if (attempt < maxRetries)
                {
                    System.Threading.Thread.Sleep(2000);
                }
                else
                {
                    logger.LogError(ex, "All database migration attempts failed. Proceeding with fallback schema guards.");
                }
            }
        }

        // Keep muted-word moderation resilient even if an older deployment missed one of the later schema changes.
        try
        {
            context.Database.ExecuteSqlRaw(@"
-- Ensure UserSettings.HideFromDiscover exists (Discover Feed Opt-Out feature - CRITICAL TOP PRIORITY)
IF COL_LENGTH('UserSettings', 'HideFromDiscover') IS NULL
BEGIN
    ALTER TABLE [UserSettings] ADD [HideFromDiscover] bit NOT NULL DEFAULT 0;
END

IF COL_LENGTH('UserSettings', 'NotificationPreferencesJson') IS NULL
BEGIN
    ALTER TABLE [UserSettings] ADD [NotificationPreferencesJson] nvarchar(max) NULL;
END

IF COL_LENGTH('UserSettings', 'EnablePostViewCounts') IS NULL
BEGIN
    ALTER TABLE [UserSettings] ADD [EnablePostViewCounts] bit NOT NULL DEFAULT 1;
END

IF COL_LENGTH('UserSettings', 'EnableThreadNumbering') IS NULL
BEGIN
    ALTER TABLE [UserSettings] ADD [EnableThreadNumbering] bit NOT NULL DEFAULT 0;
END

IF COL_LENGTH('Posts', 'EditedAt') IS NULL
BEGIN
    ALTER TABLE [Posts] ADD [EditedAt] datetime2 NULL;
END

IF OBJECT_ID('PostVersions', 'U') IS NULL
BEGIN
    CREATE TABLE [PostVersions] (
        [Id] uniqueidentifier NOT NULL DEFAULT (newsequentialid()),
        [PostId] uniqueidentifier NOT NULL,
        [VersionNumber] int NOT NULL,
        [Content] nvarchar(max) NULL,
        [FacetsJson] nvarchar(max) NULL,
        [AltTextsJson] nvarchar(max) NULL,
        [Cid] nvarchar(200) NULL,
        [CreatedAt] datetime2 NOT NULL DEFAULT (getutcdate()),
        CONSTRAINT [PK_PostVersions] PRIMARY KEY ([Id]),
        CONSTRAINT [FK_PostVersion_Post] FOREIGN KEY ([PostId]) REFERENCES [Posts] ([Id]) ON DELETE CASCADE
    );
    CREATE UNIQUE INDEX [IX_PostVersions_PostId_VersionNumber] ON [PostVersions] ([PostId], [VersionNumber]);
END

-- Ensure Feeds have IsOfficial (top-priority: referenced by handshake on startup)
IF COL_LENGTH('Feeds', 'IsOfficial') IS NULL
BEGIN
    ALTER TABLE [Feeds] ADD [IsOfficial] bit NOT NULL DEFAULT 0;
END

-- Ensure IsBanned exists on Users (may be missing after a clean DB reset)
IF COL_LENGTH('Users', 'IsBanned') IS NULL
BEGIN
    ALTER TABLE [Users] ADD [IsBanned] bit NOT NULL DEFAULT 0;
END

IF COL_LENGTH('Users', 'IsVerified') IS NULL
BEGIN
    ALTER TABLE [Users] ADD [IsVerified] bit NOT NULL DEFAULT 0;
END

IF COL_LENGTH('Users', 'BlueskyAccessToken') IS NULL
BEGIN
    ALTER TABLE [Users] ADD [BlueskyAccessToken] nvarchar(max) NULL;
END

IF COL_LENGTH('Users', 'BlueskyRefreshToken') IS NULL
BEGIN
    ALTER TABLE [Users] ADD [BlueskyRefreshToken] nvarchar(max) NULL;
END

IF COL_LENGTH('Users', 'EmailConfirmed') IS NULL
BEGIN
    ALTER TABLE [Users] ADD [EmailConfirmed] bit NOT NULL DEFAULT 1;
END

IF COL_LENGTH('Users', 'Pronouns') IS NULL
BEGIN
    ALTER TABLE [Users] ADD [Pronouns] nvarchar(200) NULL;
END

IF COL_LENGTH('Users', 'StatusJson') IS NULL
BEGIN
    ALTER TABLE [Users] ADD [StatusJson] nvarchar(max) NULL;
END

IF COL_LENGTH('MutedWords', 'CreatedAt') IS NULL
BEGIN
    ALTER TABLE [MutedWords] ADD [CreatedAt] datetime2 NOT NULL CONSTRAINT [DF_MutedWords_CreatedAt] DEFAULT ((getutcdate()));
END
IF COL_LENGTH('MutedWords', 'MuteBehavior') IS NULL
BEGIN
    ALTER TABLE [MutedWords] ADD [MuteBehavior] nvarchar(20) NOT NULL CONSTRAINT [DF_MutedWords_MuteBehavior] DEFAULT N'hide';
END
IF COL_LENGTH('MutedWords', 'Targets') IS NULL
BEGIN
    ALTER TABLE [MutedWords] ADD [Targets] nvarchar(50) NOT NULL CONSTRAINT [DF_MutedWords_Targets] DEFAULT N'content';
END
IF COL_LENGTH('MutedWords', 'ExpiresAt') IS NULL
BEGIN
    ALTER TABLE [MutedWords] ADD [ExpiresAt] datetime2 NULL;
END
IF COL_LENGTH('MutedWords', 'ExcludeFollowing') IS NULL
BEGIN
    ALTER TABLE [MutedWords] ADD [ExcludeFollowing] bit NOT NULL CONSTRAINT [DF_MutedWords_ExcludeFollowing] DEFAULT ((0));
END

-- Ensure Interaction tables have all ATProto columns
IF COL_LENGTH('Bookmarks', 'Tid') IS NULL ALTER TABLE [Bookmarks] ADD [Tid] nvarchar(20) NULL;
IF COL_LENGTH('Bookmarks', 'Cid') IS NULL ALTER TABLE [Bookmarks] ADD [Cid] nvarchar(100) NULL;
IF COL_LENGTH('Bookmarks', 'CreatedAt') IS NULL ALTER TABLE [Bookmarks] ADD [CreatedAt] datetime2 NULL;

IF COL_LENGTH('Likes', 'Tid') IS NULL ALTER TABLE [Likes] ADD [Tid] nvarchar(20) NULL;
IF COL_LENGTH('Likes', 'Cid') IS NULL ALTER TABLE [Likes] ADD [Cid] nvarchar(100) NULL;
IF COL_LENGTH('Likes', 'Uri') IS NULL ALTER TABLE [Likes] ADD [Uri] nvarchar(200) NULL;
IF COL_LENGTH('Likes', 'CreatedAt') IS NULL ALTER TABLE [Likes] ADD [CreatedAt] datetime2 NULL;

IF COL_LENGTH('Reposts', 'Tid') IS NULL ALTER TABLE [Reposts] ADD [Tid] nvarchar(20) NULL;
IF COL_LENGTH('Reposts', 'Cid') IS NULL ALTER TABLE [Reposts] ADD [Cid] nvarchar(100) NULL;
IF COL_LENGTH('Reposts', 'Uri') IS NULL ALTER TABLE [Reposts] ADD [Uri] nvarchar(200) NULL;
IF COL_LENGTH('Reposts', 'CreatedAt') IS NULL ALTER TABLE [Reposts] ADD [CreatedAt] datetime2 NULL;

IF COL_LENGTH('UserFollows', 'Tid') IS NULL ALTER TABLE [UserFollows] ADD [Tid] nvarchar(20) NULL;
IF COL_LENGTH('UserFollows', 'Cid') IS NULL ALTER TABLE [UserFollows] ADD [Cid] nvarchar(100) NULL;
IF COL_LENGTH('UserFollows', 'Uri') IS NULL ALTER TABLE [UserFollows] ADD [Uri] nvarchar(200) NULL;
IF COL_LENGTH('UserFollows', 'CreatedAt') IS NULL ALTER TABLE [UserFollows] ADD [CreatedAt] datetime2 NULL;

IF COL_LENGTH('Posts', 'Tid') IS NULL ALTER TABLE [Posts] ADD [Tid] nvarchar(20) NULL;
IF COL_LENGTH('Posts', 'Cid') IS NULL ALTER TABLE [Posts] ADD [Cid] nvarchar(100) NULL;
IF COL_LENGTH('Posts', 'ViewCount') IS NULL ALTER TABLE [Posts] ADD [ViewCount] int NOT NULL DEFAULT 0;

IF COL_LENGTH('Notifications', 'Tid') IS NULL ALTER TABLE [Notifications] ADD [Tid] nvarchar(20) NULL;
IF COL_LENGTH('Notifications', 'CreatedAt') IS NULL ALTER TABLE [Notifications] ADD [CreatedAt] datetime2 NULL;

-- Ensure UserListSubscriptions exists
IF NOT EXISTS (SELECT * FROM sys.objects WHERE object_id = OBJECT_ID('[UserListSubscriptions]') AND type in (N'U'))
BEGIN
    CREATE TABLE [UserListSubscriptions] (
        [UserId] uniqueidentifier NOT NULL,
        [ListId] uniqueidentifier NOT NULL,
        [PinnedOrder] int NOT NULL DEFAULT 0,
        [CreatedAt] datetime2 NOT NULL DEFAULT GETUTCDATE(),
        CONSTRAINT [PK_UserListSubscription] PRIMARY KEY ([UserId], [ListId])
    );
END

-- Ensure PostMedia is aligned
IF COL_LENGTH('PostMedia', 'Cid') IS NULL ALTER TABLE [PostMedia] ADD [Cid] nvarchar(100) NULL;
IF COL_LENGTH('PostMedia', 'ThumbnailUrl') IS NULL ALTER TABLE [PostMedia] ADD [ThumbnailUrl] nvarchar(4000) NULL;
IF COL_LENGTH('PostMedia', 'Position') IS NULL ALTER TABLE [PostMedia] ADD [Position] int NULL;
IF COL_LENGTH('PostMedia', 'IsDeleted') IS NULL ALTER TABLE [PostMedia] ADD [IsDeleted] bit NULL DEFAULT 0;

-- Ensure Lists and ListMembers have ATProto columns
IF COL_LENGTH('Lists', 'Uri') IS NULL
BEGIN
    ALTER TABLE [Lists] ADD [Uri] nvarchar(max) NULL;
END
IF COL_LENGTH('Lists', 'Cid') IS NULL
BEGIN
    ALTER TABLE [Lists] ADD [Cid] nvarchar(max) NULL;
END
IF COL_LENGTH('ListMembers', 'Status') IS NULL
BEGIN
    ALTER TABLE [ListMembers] ADD [Status] int NOT NULL DEFAULT 0;
END
IF COL_LENGTH('ListMembers', 'Uri') IS NULL
BEGIN
    ALTER TABLE [ListMembers] ADD [Uri] nvarchar(max) NULL;
END
IF COL_LENGTH('ListMembers', 'Cid') IS NULL
BEGIN
    ALTER TABLE [ListMembers] ADD [Cid] nvarchar(max) NULL;
END
IF COL_LENGTH('BlockedAccounts', 'Uri') IS NULL
BEGIN
    ALTER TABLE [BlockedAccounts] ADD [Uri] nvarchar(max) NULL;
END
IF COL_LENGTH('BlockedAccounts', 'Cid') IS NULL
BEGIN
    ALTER TABLE [BlockedAccounts] ADD [Cid] nvarchar(max) NULL;
END
IF COL_LENGTH('BlockedAccounts', 'Tid') IS NULL
BEGIN
    ALTER TABLE [BlockedAccounts] ADD [Tid] nvarchar(max) NULL;
END

-- Ensure Posts.BookmarksCount has a default constraint
IF COL_LENGTH('Posts', 'BookmarksCount') IS NOT NULL
BEGIN
    -- Update any existing NULL values
    UPDATE Posts SET BookmarksCount = 0 WHERE BookmarksCount IS NULL;
    
    -- Add default constraint if it doesn't exist
    IF NOT EXISTS (SELECT * FROM sys.default_constraints WHERE name = 'DF_Posts_BookmarksCount' AND parent_object_id = OBJECT_ID('Posts'))
    BEGIN
        ALTER TABLE Posts ADD CONSTRAINT DF_Posts_BookmarksCount DEFAULT 0 FOR BookmarksCount;
    END
END

-- Performance optimization indices for Firehose and fast bookmark/status lookups
IF NOT EXISTS (SELECT * FROM sys.indexes WHERE name = 'IX_Posts_Uri' AND object_id = OBJECT_ID('Posts'))
   AND EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID('Posts') AND name = 'Uri' AND max_length BETWEEN 1 AND 900)
BEGIN CREATE INDEX [IX_Posts_Uri] ON [Posts] ([Uri]); END

IF NOT EXISTS (SELECT * FROM sys.indexes WHERE name = 'IX_Posts_Tid_Covering' AND object_id = OBJECT_ID('Posts'))
BEGIN CREATE INDEX [IX_Posts_Tid_Covering] ON [Posts] ([Tid]) INCLUDE ([Uri], [AuthorId], [BookmarksCount], [IsDeleted]); END

IF NOT EXISTS (SELECT * FROM sys.indexes WHERE name = 'IX_Bookmarks_UserId_CreatedAt' AND object_id = OBJECT_ID('Bookmarks'))
BEGIN CREATE INDEX [IX_Bookmarks_UserId_CreatedAt] ON [Bookmarks] ([UserId], [CreatedAt] DESC) INCLUDE ([PostId], [Tid]); END

IF NOT EXISTS (SELECT * FROM sys.indexes WHERE name = 'IX_Likes_Uri' AND object_id = OBJECT_ID('Likes'))
BEGIN CREATE INDEX [IX_Likes_Uri] ON [Likes] ([Uri]); END

IF NOT EXISTS (SELECT * FROM sys.indexes WHERE name = 'IX_UserFollows_Uri' AND object_id = OBJECT_ID('UserFollows'))
BEGIN CREATE INDEX [IX_UserFollows_Uri] ON [UserFollows] ([Uri]); END

IF NOT EXISTS (SELECT * FROM sys.indexes WHERE name = 'IX_Reposts_Uri' AND object_id = OBJECT_ID('Reposts'))
BEGIN CREATE INDEX [IX_Reposts_Uri] ON [Reposts] ([Uri]); END

IF NOT EXISTS (SELECT * FROM sys.indexes WHERE name = 'IX_BlockedAccounts_Uri' AND object_id = OBJECT_ID('BlockedAccounts'))
BEGIN CREATE INDEX [IX_BlockedAccounts_Uri] ON [BlockedAccounts] ([Uri]); END

-- Ensure Conversations have IsAccepted and GroupName
IF COL_LENGTH('Conversations', 'IsAccepted') IS NULL
BEGIN
    ALTER TABLE [Conversations] ADD [IsAccepted] bit NOT NULL DEFAULT 1;
END
IF COL_LENGTH('Conversations', 'GroupName') IS NULL
BEGIN
    ALTER TABLE [Conversations] ADD [GroupName] nvarchar(max) NULL;
END

-- Ensure UserSettings.HideFromDiscover exists (Discover Feed Opt-Out feature)
IF COL_LENGTH('UserSettings', 'HideFromDiscover') IS NULL
BEGIN
    ALTER TABLE [UserSettings] ADD [HideFromDiscover] bit NOT NULL DEFAULT 0;
END

IF COL_LENGTH('UserSettings', 'NotificationPreferencesJson') IS NULL
BEGIN
    ALTER TABLE [UserSettings] ADD [NotificationPreferencesJson] nvarchar(max) NULL;
END

IF COL_LENGTH('UserSettings', 'EnablePostViewCounts') IS NULL
BEGIN
    ALTER TABLE [UserSettings] ADD [EnablePostViewCounts] bit NOT NULL DEFAULT 1;
END

IF COL_LENGTH('UserSettings', 'EnableThreadNumbering') IS NULL
BEGIN
    ALTER TABLE [UserSettings] ADD [EnableThreadNumbering] bit NOT NULL DEFAULT 0;
END

IF COL_LENGTH('Posts', 'EditedAt') IS NULL
BEGIN
    ALTER TABLE [Posts] ADD [EditedAt] datetime2 NULL;
END

IF OBJECT_ID('PostVersions', 'U') IS NULL
BEGIN
    CREATE TABLE [PostVersions] (
        [Id] uniqueidentifier NOT NULL DEFAULT (newsequentialid()),
        [PostId] uniqueidentifier NOT NULL,
        [VersionNumber] int NOT NULL,
        [Content] nvarchar(max) NULL,
        [FacetsJson] nvarchar(max) NULL,
        [AltTextsJson] nvarchar(max) NULL,
        [Cid] nvarchar(200) NULL,
        [CreatedAt] datetime2 NOT NULL DEFAULT (getutcdate()),
        CONSTRAINT [PK_PostVersions] PRIMARY KEY ([Id]),
        CONSTRAINT [FK_PostVersion_Post] FOREIGN KEY ([PostId]) REFERENCES [Posts] ([Id]) ON DELETE CASCADE
    );
    CREATE UNIQUE INDEX [IX_PostVersions_PostId_VersionNumber] ON [PostVersions] ([PostId], [VersionNumber]);
END
");
            logger.LogInformation("Verified muted word schema.");
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to verify muted word schema.");
        }

        // Dedicated AccessLogs schema creation
        try
        {
            context.Database.ExecuteSqlRaw(@"
IF OBJECT_ID('AccessLogs', 'U') IS NULL
BEGIN
    CREATE TABLE [AccessLogs] (
        [Id] uniqueidentifier NOT NULL DEFAULT NEWSEQUENTIALID(),
        [UserId] uniqueidentifier NULL,
        [Handle] nvarchar(256) NOT NULL DEFAULT N'',
        [IpAddress] nvarchar(64) NOT NULL DEFAULT N'',
        [UserAgent] nvarchar(512) NULL,
        [Action] nvarchar(50) NOT NULL DEFAULT N'login',
        [CreatedAt] datetime2 NOT NULL DEFAULT GETUTCDATE(),
        CONSTRAINT [PK_AccessLogs] PRIMARY KEY ([Id]),
        CONSTRAINT [FK_AccessLogUser] FOREIGN KEY ([UserId]) REFERENCES [Users]([Id]) ON DELETE SET NULL
    );
    CREATE INDEX [IX_AccessLogs_CreatedAt] ON [AccessLogs] ([CreatedAt]);
    CREATE INDEX [IX_AccessLogs_Handle] ON [AccessLogs] ([Handle]);
END
");
            logger.LogInformation("Verified AccessLogs schema.");
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to verify AccessLogs schema.");
        }

        // Dedicated ProfileLinks schema creation
        try
        {
            context.Database.ExecuteSqlRaw(@"
IF OBJECT_ID('ProfileLinks', 'U') IS NULL
BEGIN
    CREATE TABLE [ProfileLinks] (
        [Id] uniqueidentifier NOT NULL DEFAULT NEWSEQUENTIALID(),
        [UserId] uniqueidentifier NOT NULL,
        [Url] nvarchar(2048) NOT NULL,
        [Title] nvarchar(64) NULL,
        [IconUrl] nvarchar(2048) NULL,
        [SortOrder] int NOT NULL DEFAULT 0,
        [RecordUri] nvarchar(512) NULL,
        [RecordCid] nvarchar(128) NULL,
        [CreatedAt] datetime2 NOT NULL DEFAULT GETUTCDATE(),
        CONSTRAINT [PK_ProfileLinks] PRIMARY KEY ([Id]),
        CONSTRAINT [FK_ProfileLinkUser] FOREIGN KEY ([UserId]) REFERENCES [Users]([Id]) ON DELETE CASCADE
    );
    CREATE INDEX [IX_ProfileLinks_UserId_SortOrder] ON [ProfileLinks] ([UserId], [SortOrder]);
END
");
            logger.LogInformation("Verified ProfileLinks schema.");
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to verify ProfileLinks schema.");
        }

        // Dedicated PostDrafts schema creation
        try
        {
            context.Database.ExecuteSqlRaw(@"
IF OBJECT_ID('PostDrafts', 'U') IS NULL
BEGIN
    CREATE TABLE [PostDrafts] (
        [Id] uniqueidentifier NOT NULL DEFAULT NEWSEQUENTIALID(),
        [UserId] uniqueidentifier NOT NULL,
        [DraftId] nvarchar(64) NOT NULL,
        [PayloadJson] nvarchar(max) NOT NULL,
        [CreatedAt] datetime2 NOT NULL DEFAULT GETUTCDATE(),
        [UpdatedAt] datetime2 NOT NULL DEFAULT GETUTCDATE(),
        CONSTRAINT [PK_PostDrafts] PRIMARY KEY ([Id]),
        CONSTRAINT [FK_PostDraftUser] FOREIGN KEY ([UserId]) REFERENCES [Users]([Id]) ON DELETE CASCADE
    );
    CREATE UNIQUE INDEX [IX_PostDrafts_UserId_DraftId] ON [PostDrafts] ([UserId], [DraftId]);
END
");
            logger.LogInformation("Verified PostDrafts schema.");
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to verify PostDrafts schema.");
        }

        // Dedicated ModerationInbox schema creation
        try
        {
            context.Database.ExecuteSqlRaw(@"
IF COL_LENGTH('Reports', 'ResolutionNote') IS NULL
BEGIN
    ALTER TABLE [Reports] ADD [ResolutionNote] nvarchar(1000) NULL;
END
IF COL_LENGTH('Reports', 'ReviewedByAdminId') IS NULL
BEGIN
    ALTER TABLE [Reports] ADD [ReviewedByAdminId] uniqueidentifier NULL;
END
IF COL_LENGTH('Reports', 'ReviewedAt') IS NULL
BEGIN
    ALTER TABLE [Reports] ADD [ReviewedAt] datetime2 NULL;
END

IF OBJECT_ID('ModerationNotices', 'U') IS NULL
BEGIN
    CREATE TABLE [ModerationNotices] (
        [Id] uniqueidentifier NOT NULL DEFAULT NEWSEQUENTIALID(),
        [UserId] uniqueidentifier NOT NULL,
        [ActionType] nvarchar(32) NOT NULL DEFAULT N'info',
        [Title] nvarchar(200) NOT NULL,
        [Message] nvarchar(max) NOT NULL,
        [SubjectType] nvarchar(32) NULL,
        [SubjectUri] nvarchar(512) NULL,
        [LabelVal] nvarchar(100) NULL,
        [StrikePoints] int NOT NULL DEFAULT 0,
        [ExpiresAt] datetime2 NULL,
        [IsResolved] bit NOT NULL DEFAULT 0,
        [IsRead] bit NOT NULL DEFAULT 0,
        [CreatedByAdminId] uniqueidentifier NULL,
        [RelatedReportId] uniqueidentifier NULL,
        [ExternalId] nvarchar(256) NULL,
        [CreatedAt] datetime2 NOT NULL DEFAULT GETUTCDATE(),
        CONSTRAINT [PK_ModerationNotices] PRIMARY KEY ([Id]),
        CONSTRAINT [FK_ModerationNoticeUser] FOREIGN KEY ([UserId]) REFERENCES [Users]([Id]) ON DELETE CASCADE
    );
    CREATE INDEX [IX_ModerationNotices_UserId_CreatedAt] ON [ModerationNotices] ([UserId], [CreatedAt]);
    CREATE INDEX [IX_ModerationNotices_UserId_ExternalId] ON [ModerationNotices] ([UserId], [ExternalId]);
END

IF OBJECT_ID('ModerationAppeals', 'U') IS NULL
BEGIN
    CREATE TABLE [ModerationAppeals] (
        [Id] uniqueidentifier NOT NULL DEFAULT NEWSEQUENTIALID(),
        [NoticeId] uniqueidentifier NOT NULL,
        [UserId] uniqueidentifier NOT NULL,
        [Reason] nvarchar(1000) NOT NULL,
        [Status] nvarchar(20) NOT NULL DEFAULT N'pending',
        [ResolutionNote] nvarchar(1000) NULL,
        [ReviewedByAdminId] uniqueidentifier NULL,
        [ReviewedAt] datetime2 NULL,
        [CreatedAt] datetime2 NOT NULL DEFAULT GETUTCDATE(),
        CONSTRAINT [PK_ModerationAppeals] PRIMARY KEY ([Id]),
        CONSTRAINT [FK_ModerationAppealNotice] FOREIGN KEY ([NoticeId]) REFERENCES [ModerationNotices]([Id]) ON DELETE CASCADE,
        CONSTRAINT [FK_ModerationAppealUser] FOREIGN KEY ([UserId]) REFERENCES [Users]([Id])
    );
    CREATE INDEX [IX_ModerationAppeals_Status_CreatedAt] ON [ModerationAppeals] ([Status], [CreatedAt]);
    CREATE INDEX [IX_ModerationAppeals_NoticeId] ON [ModerationAppeals] ([NoticeId]);
END
");
            logger.LogInformation("Verified ModerationInbox schema.");
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to verify ModerationInbox schema.");
        }


        // --- SEED AI FEEDS AND INTERESTS ---
        try
        {
            var feedService = services.GetRequiredService<IFeedService>();
            await feedService.PreSeedFeedsAsync();
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "An error occurred during AI feed seeding.");
        }

        // --- CLEANUP REMOTE USER LISTS (MIGRATION) ---
        try
        {
            logger.LogInformation("Starting automatic cleanup of remote user lists...");
            var migrationService = services.GetRequiredService<ListMigrationService>();
            var stats = await migrationService.GetCleanupStatsAsync();
            
            if (stats.TotalRecordsToRemove > 0)
            {
                logger.LogInformation($"Found {stats.TotalRecordsToRemove} remote user list records to clean up (Lists: {stats.ListsToRemove}, Members: {stats.MembersToRemove}, Subscriptions: {stats.SubscriptionsToRemove}, Posts: {stats.PostsToRemove})");
                var totalRemoved = await migrationService.CleanupRemoteUserListsAsync();
                logger.LogInformation($"Successfully cleaned up {totalRemoved} remote user list records from local database.");
            }
            else
            {
                logger.LogInformation("No remote user list records found to clean up.");
            }
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "An error occurred during remote user lists cleanup. This is non-critical.");
        }
    }
    catch (Exception ex)
    {
        var logger = services.GetRequiredService<ILogger<Program>>();
        logger.LogError(ex, "An error occurred while migrating the database.");
    }

    if (args.Contains("--test-mst"))
    {
        await MstTestRunner.RunTests(services);
        Environment.Exit(0);
    }

    if (args.Contains("--seed-sync-test"))
    {
        await MstTestRunner.SeedRepo(services);
        Environment.Exit(0);
    }
}


// WeatherForecast remains as a minimal API example
var summaries = new[]
{
    "Freezing", "Bracing", "Chilly", "Cool", "Mild", "Warm", "Balmy", "Hot", "Sweltering", "Scorching"
};

app.MapGet("/weatherforecast", () =>
    {
        var forecast = Enumerable.Range(1, 5).Select(index =>
                new WeatherForecast
                (
                    DateOnly.FromDateTime(DateTime.Now.AddDays(index)),
                    Random.Shared.Next(-20, 55),
                    summaries[Random.Shared.Next(summaries.Length)]
                ))
            .ToArray();
        return forecast;
    })
    .WithName("GetWeatherForecast");

app.Run();

record WeatherForecast(DateOnly Date, int TemperatureC, string? Summary)
{
    public int TemperatureF => 32 + (int)(TemperatureC / 0.5556);
}
