using System.Threading.Channels;
//using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using VoiceAgentStudio.Application.Campaigns.DTOs;
using VoiceAgentStudio.Application.Chat;
using VoiceAgentStudio.Application.Chat.DTOs;
using VoiceAgentStudio.Application.Common.Interfaces;
using VoiceAgentStudio.Domain.Entities;
using VoiceAgentStudio.Domain.Enums;

namespace VoiceAgentStudio.Infrastructure.Campaigns;

// ── Execution queue ───────────────────────────────────────────────────

public class CampaignExecutionQueue : ICampaignExecutionQueue
{
    private readonly Channel<Guid> _channel = Channel.CreateUnbounded<Guid>(
        new UnboundedChannelOptions { SingleReader = true });

    public void Enqueue(Guid campaignId)
        => _channel.Writer.TryWrite(campaignId);

    public ChannelReader<Guid> Reader => _channel.Reader;
}

// ── Background service ────────────────────────────────────────────────

/// <summary>
/// Processes queued campaigns in the background.
/// For each pending session: calls the AI, builds a simulated conversation,
/// persists messages, and broadcasts updates via SignalR.
/// </summary>
public class CampaignExecutionService : BackgroundService
{
    private readonly CampaignExecutionQueue _queue;
    private readonly IServiceProvider _services;
    private readonly ILogger<CampaignExecutionService> _logger;

    // Delay between sessions to simulate real pacing (not overwhelm free-tier API)
    private static readonly TimeSpan SessionDelay = TimeSpan.FromSeconds(2);

    public CampaignExecutionService(
        CampaignExecutionQueue queue,
        IServiceProvider services,
        ILogger<CampaignExecutionService> logger)
    {
        _queue = queue;
        _services = services;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        await foreach (var campaignId in _queue.Reader.ReadAllAsync(ct))
        {
            try
            {
                await ProcessCampaignAsync(campaignId, ct);
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Campaign execution failed: {Id}", campaignId);
            }
        }
    }

    private async Task ProcessCampaignAsync(Guid campaignId, CancellationToken ct)
    {
        _logger.LogInformation("Starting execution for campaign {Id}", campaignId);

        using var scope = _services.CreateScope();
        var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var orchestrator = scope.ServiceProvider.GetRequiredService<IAiOrchestrator>();
        var notifier = scope.ServiceProvider.GetRequiredService<IRealtimeNotifier>();

        while (!ct.IsCancellationRequested)
        {
            // Re-check campaign status on each iteration (supports Pause)
            var campaign = await uow.Campaigns.GetWithDetailsAsync(campaignId, ct);
            if (campaign is null || campaign.Status != CampaignStatus.Running) break;

            var pendingSessions = await uow.Sessions.GetPendingAsync(campaignId, ct);
            var pending = pendingSessions.ToList();

            if (pending.Count == 0)
            {
                // All sessions processed — mark campaign complete
                campaign.Status = CampaignStatus.Completed;
                campaign.CompletedAt = DateTime.UtcNow;
                campaign.UpdatedAt = DateTime.UtcNow;
                await uow.Campaigns.UpdateAsync(campaign, ct);
                await uow.SaveChangesAsync(ct);
                
                await notifier.NotifyCampaignCompletedAsync(new
                {
                    campaignId,
                    completedAt = campaign.CompletedAt
                }, campaignId, ct);
                break;
            }

            // Process one session at a time
            var session = pending.First();
            await ProcessSessionAsync(session, campaign.Agent!, uow, orchestrator, notifier, ct);

            await Task.Delay(SessionDelay, ct);
        }
    }

    private async Task ProcessSessionAsync(
        Session session,
        Agent agent,
        IUnitOfWork uow,
        IAiOrchestrator orchestrator,
        IRealtimeNotifier notifier,
        CancellationToken ct)
    {
        // Load contact for personalization
        var contact = await uow.Contacts.GetByIdAsync(session.ContactId, ct);
        if (contact is null) return;

        // ── 1. Mark session as Active ─────────────────────────────────
        session.Status = SessionStatus.Active;
        session.StartedAt = DateTime.UtcNow;
        await uow.Sessions.UpdateAsync(session, ct);
        await uow.SaveChangesAsync(ct);
        await BroadcastSessionUpdate(notifier, session, contact, ct);

        var conversationHistory = new List<ChatMessageDto>();
        var messagesToSave = new List<Message>();

        try
        {
            // ── 2. Generate opening user message (simulates customer pickup) ──
            var openingMessage = BuildOpeningMessage(contact, agent);
            conversationHistory.Add(new ChatMessageDto { Role = "user", Content = openingMessage });
            messagesToSave.Add(new Message
            {
                SessionId = session.Id,
                Role = "user",
                Content = openingMessage
            });

            // ── 3. Check for escalation before calling AI ─────────────
            var escalation = orchestrator.CheckEscalation(agent, openingMessage);
            if (escalation.ShouldEscalate)
            {
                session.WasEscalated = true;
                session.EscalationReason = escalation.Reason;
                session.Status = SessionStatus.Transferred;
                session.DetectedIntention = IntentionType.NeedsHuman;
            }
            else
            {
                // ── 4. Get AI response (collect streamed tokens) ──────────
                var aiResponseText = await CollectStreamAsync(
                    orchestrator, agent, conversationHistory, openingMessage, ct);

                conversationHistory.Add(new ChatMessageDto { Role = "assistant", Content = aiResponseText });
                messagesToSave.Add(new Message
                {
                    SessionId = session.Id,
                    Role = "assistant",
                    Content = aiResponseText
                });

                // ── 5. Determine session outcome ──────────────────────────
                session.DetectedIntention = DetectIntention(aiResponseText);
                session.Status = session.DetectedIntention == IntentionType.NeedsHuman
                    ? SessionStatus.Transferred
                    : SessionStatus.Completed;
            }

            session.MessageCount = messagesToSave.Count;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Session {Id} failed: {Msg}", session.Id, ex.Message);
            session.Status = SessionStatus.Failed;
            // La columna admite 500 caracteres: un error largo del proveedor no debe impedir guardar la sesión
            session.EscalationReason = ex.Message.Length > 500 ? ex.Message[..500] : ex.Message;
        }

        // ── 6. Persist messages and finalize session ──────────────────
        session.EndedAt = DateTime.UtcNow;
        session.UpdatedAt = DateTime.UtcNow;

        await uow.Messages.AddRangeAsync(messagesToSave, ct);
        await uow.Sessions.UpdateAsync(session, ct);
        await uow.SaveChangesAsync(ct);

        await BroadcastSessionUpdate(notifier, session, contact, ct);
    }

    // ── Helpers ───────────────────────────────────────────────────────

    private static async Task<string> CollectStreamAsync(
        IAiOrchestrator orchestrator,
        Agent agent,
        List<ChatMessageDto> history,
        string userMessage,
        CancellationToken ct)
    {
        var sb = new System.Text.StringBuilder();
        await foreach (var token in orchestrator.StreamResponseAsync(agent, history, userMessage, ct))
            sb.Append(token);
        return sb.ToString();
    }

    private static string BuildOpeningMessage(Contact contact, Agent agent)
    {
        var context = !string.IsNullOrWhiteSpace(contact.CustomContext)
            ? $" Contexto: {contact.CustomContext}."
            : string.Empty;

        return $"Hola, soy {contact.FullName}.{context} Tengo unos minutos para hablar.";
    }

    // Palabras clave en español (idioma de los agentes) y en inglés
    private static IntentionType DetectIntention(string response)
    {
        var lower = response.ToLowerInvariant();

        bool Has(params string[] words) => words.Any(lower.Contains);

        if (Has("transfer", "asesor humano", "agente humano", "human agent", "supervisor"))
            return IntentionType.NeedsHuman;
        if (Has("no le interesa", "no te interesa", "not interested", "cancel", "no, thank"))
            return IntentionType.Objection;
        if (Has("agend", "activación", "activamos", "schedule", "appointment", "demo"))
            return IntentionType.Closed;
        if (Has("gracias", "perfecto", "excelente", "thank", "perfect", "great"))
            return IntentionType.Satisfied;

        return IntentionType.Interested;
    }

    //private static async Task BroadcastSessionUpdate(
    //    IHubContext<API.Hubs.CampaignMonitorHub> hub,
    //    Session session,
    //    Contact contact,
    //    CancellationToken ct)
    //{
    //    await hub.Clients.Group(session.CampaignId.ToString())
    //        .SendAsync(MonitorHubEvents.SessionUpdated, new
    //        {
    //            id = session.Id,
    //            contactName = contact.FullName,
    //            phoneNumber = contact.PhoneNumber,
    //            status = session.Status.ToString(),
    //            detectedIntention = session.DetectedIntention.ToString(),
    //            messageCount = session.MessageCount,
    //            wasEscalated = session.WasEscalated,
    //            startedAt = session.StartedAt,
    //            endedAt = session.EndedAt
    //        }, ct);
    //}

    private static async Task BroadcastSessionUpdate(
    IRealtimeNotifier notifier,
    Session session,
    Contact contact,
    CancellationToken ct)
    {
        await notifier.NotifySessionUpdatedAsync(new
        {
            id = session.Id,
            contactName = contact.FullName,
            phoneNumber = contact.PhoneNumber,
            status = session.Status.ToString(),
            detectedIntention = session.DetectedIntention.ToString(),
            messageCount = session.MessageCount,
            wasEscalated = session.WasEscalated,
            startedAt = session.StartedAt,
            endedAt = session.EndedAt
        }, session.CampaignId, ct);
    }
}
