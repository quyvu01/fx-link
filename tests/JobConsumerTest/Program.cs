using System.Data;
using System.Reflection;
using FxLink.Abstractions;
using FxLink.EntityFramework.Extensions;
using FxLink.EntityFramework.Registries;
using FxLink.Extensions;
using FxLink.RabbitMq.Extensions;
using FxLink.Statics;
using JobConsumerTest.DbContexts;
using JobConsumerTest.JobConsumers;
using Microsoft.EntityFrameworkCore;
using Microsoft.OpenApi.Models;
using Serilog;

var builder = WebApplication.CreateBuilder(args);

// Add services to the container.
// Learn more about configuring OpenAPI at https://aka.ms/aspnet/openapi
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(c =>
{
    c.SwaggerDoc("v1", new OpenApiInfo
    {
        Title = "FxLink Order Sample",
        Version = "v1",
        Description = "Order service: plain pub/sub, raw request/reply, and cross-service messaging " +
                      "with the Payment service. The state machine demo lives in the StateMachine service."
    });
});

Log.Logger = new LoggerConfiguration()
    .MinimumLevel.Information()
    .WriteTo.Console()
    .CreateLogger();

builder.Services.AddSerilog((services, lc) => lc
    .ReadFrom.Configuration(builder.Configuration)
    .ReadFrom.Services(services)
    .Enrich.FromLogContext());


builder.Services.AddDbContextPool<JobConsumerDbContext>(options =>
{
    options.UseNpgsql("Host=localhost;Username=postgres;Password=Abcd@2021;Database=FxLinkJobConsumer", b =>
    {
        b.MigrationsAssembly(Assembly.GetExecutingAssembly().GetName().Name);
        b.UseQuerySplittingBehavior(QuerySplittingBehavior.SingleQuery);
    });
});


builder.Services.AddFxLink(opts =>
{
    opts.AddConsumersFromAssemblies(typeof(Program).Assembly);

    opts.AddConsumerDefinitionsFromAssemblies(typeof(Program).Assembly);

    opts.AddMessageDefinitionsFromAssemblies(typeof(Program).Assembly);

    opts.AddJobConsumerStateMachines(options =>
        {
            options.SlotWaitTime = TimeSpan.FromSeconds(5); // chờ bao lâu rồi xin slot lại
            options.StatusCheckInterval = TimeSpan.FromSeconds(30); // kiểm tra job đang chạy còn sống không
            options.HeartbeatTimeout = TimeSpan.FromMinutes(1); // loại instance không còn heartbeat
            options.SuspectJobRetryCount = 3; // retry job "mất tích" (instance chết)
            options.SuspectJobRetryDelay = TimeSpan.FromSeconds(10);
            options.ConcurrentMessageLimit = 1; // SQLite chỉ có một writer; DB khác thì tăng lên
            options.FinalizeCompleted = false; // false: giữ job đã xong trong DB để truy vấn
        })
        .EntityFrameworkRepository(cfg =>
        {
            cfg.SetIsolationLevel(IsolationLevel.ReadCommitted);
            cfg.UseConcurrencyMode(x => x.Pessimistic(SqlDialect.PostgreSql));
            cfg.DbContextFactory(sp => sp.GetRequiredService<JobConsumerDbContext>());
        });

    opts.AddRabbitMq(config =>
    {
        config.Host("localhost", "fxlink");
        config.Durable(true);
    });
    
    opts.UseRabbitMqDelayScheduler();
});

var app = builder.Build();

// Configure the HTTP request pipeline.
app.UseSwagger();
app.UseSwaggerUI();
app.UseHttpsRedirection();


app.MapPost("/convertVideo",
    async (IPublisher publisher, CancellationToken token) =>
    {
        var jobId = Id.New();
        await publisher.SubmitJobAsync<IConvertVideoRequest>(jobId, new { VideoPath = "someVideo.dat" }, token);
    });

app.Run();