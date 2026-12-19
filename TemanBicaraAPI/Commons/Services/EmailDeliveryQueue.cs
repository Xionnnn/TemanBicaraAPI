using System.Threading.Channels;
using MailKit.Net.Smtp;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace TemanBicaraAPI.Commons.Services;

public enum EmailKind { PasswordReset }

public sealed record EmailJob(EmailKind Kind, string Recipient, string Code);

/// <summary>
/// Bounded in-memory queue for code emails. Endpoints enqueue after their database commit and return at once,
/// so a slow SMTP relay or a disconnected client can no longer separate the issued ticket from the emailed code.
/// Queued jobs are lost if the process stops; the user can request a new code after the resend cooldown.
/// </summary>
public sealed class EmailDeliveryQueue(ILogger<EmailDeliveryQueue> logger)
{
    public const int Capacity = 256;

    private readonly Channel<EmailJob> channel = Channel.CreateBounded<EmailJob>(new BoundedChannelOptions(Capacity)
    {
        SingleReader = true, FullMode = BoundedChannelFullMode.Wait
    });

    internal ChannelReader<EmailJob> Reader => channel.Reader;

    /// <summary>Never blocks and never throws: a full queue is logged and the request still succeeds.</summary>
    public bool Enqueue(EmailJob job)
    {
        if (channel.Writer.TryWrite(job)) return true;
        logger.LogWarning("Email delivery queue is full; dropped a {EmailKind} email.", job.Kind);
        return false;
    }
}

public sealed class EmailDeliveryWorker(EmailDeliveryQueue queue, IServiceScopeFactory scopes,
    ILogger<EmailDeliveryWorker> logger) : BackgroundService
{
    private static readonly TimeSpan SendTimeout = TimeSpan.FromSeconds(60);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await foreach (var job in queue.Reader.ReadAllAsync(stoppingToken))
                await Deliver(job, stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
    }

    private async Task Deliver(EmailJob job, CancellationToken stoppingToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        timeout.CancelAfter(SendTimeout);
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var email = scope.ServiceProvider.GetRequiredService<IVerificationEmail>();
            switch (job.Kind)
            {
                case EmailKind.PasswordReset: await email.SendPasswordReset(job.Recipient, job.Code, timeout.Token); break;
                default: throw new InvalidOperationException("Unknown email kind.");
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            // Never log the recipient or the code.
            var smtp = ex as SmtpCommandException;
            logger.LogWarning("Queued {EmailKind} email failed. ExceptionType={ExceptionType}; InnerExceptionType={InnerExceptionType}; " +
                "SmtpStatus={SmtpStatus}; SmtpError={SmtpError}; TimedOut={TimedOut}",
                job.Kind, ex.GetType().Name, ex.InnerException?.GetType().Name,
                smtp is null ? null : (int?)smtp.StatusCode, smtp?.ErrorCode.ToString(), timeout.IsCancellationRequested);
        }
    }
}
