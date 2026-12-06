using VoiceAgentStudio.Domain.Entities;
using VoiceAgentStudio.Domain.Enums;

namespace VoiceAgentStudio.Infrastructure.Persistence;

/// <summary>
/// Datos de demostración para que el dashboard de analítica no arranque vacío:
/// campañas ya completadas en los últimos días, con sesiones y mensajes fijos.
/// No llama a la IA; usa una semilla fija para que el resultado sea siempre el mismo.
/// </summary>
public static class DemoDataSeeder
{
    private static readonly string[] FirstNames =
    [
        "Laura", "Andrés", "Camila", "Santiago", "Valentina", "Juan Pablo", "Daniela", "Felipe",
        "Natalia", "Sebastián", "Paula", "Mateo", "Juliana", "Alejandro", "Mariana", "Diego",
        "Catalina", "Nicolás", "Sofía", "Esteban", "Isabela", "Ricardo", "Luisa", "Tomás"
    ];

    private static readonly string[] LastNames =
    [
        "Gómez", "Rodríguez", "Martínez", "López", "Hernández", "Ramírez", "Torres", "Vargas",
        "Castro", "Moreno", "Rojas", "Jiménez", "Ortiz", "Suárez", "Restrepo", "Cárdenas"
    ];

    private sealed record DemoCampaign(
        string Name, string Description, Agent Agent, int Contacts, int DaysAgo, string Context);

    public static void Seed(AppDbContext context, Guid userId, Agent salesAgent, Agent reminderAgent)
    {
        var random = new Random(2026);
        var today = DateTime.UtcNow.Date;

        var campaigns = new[]
        {
            new DemoCampaign("Upgrade a postpago — Clientes VIP",
                "Ofrecer el plan premium a clientes con más de un año en prepago.",
                salesAgent, 26, 6, "Cliente prepago desde hace más de un año"),
            new DemoCampaign("Confirmación de citas — Semana 49",
                "Confirmar o reagendar las citas de control de la próxima semana.",
                reminderAgent, 22, 4, "Cita de control con medicina general"),
            new DemoCampaign("Planes familiares — Recuperación",
                "Contactar clientes que consultaron el plan familiar y no lo contrataron.",
                salesAgent, 20, 2, "Consultó el plan familiar el mes pasado"),
        };

        foreach (var demo in campaigns)
        {
            var startedAt = today.AddDays(-demo.DaysAgo).AddHours(14);
            var campaign = new Campaign
            {
                Name = demo.Name,
                Description = demo.Description,
                Status = CampaignStatus.Completed,
                AgentId = demo.Agent.Id,
                CreatedByUserId = userId,
                CreatedAt = startedAt.AddHours(-2),
                StartedAt = startedAt,
            };

            var cursor = startedAt;
            for (var i = 0; i < demo.Contacts; i++)
            {
                // Las sesiones de cada campaña se reparten en dos días para que el gráfico diario tenga forma
                if (i == demo.Contacts * 3 / 5) cursor = startedAt.AddDays(1).AddHours(-1);

                var fullName = $"{FirstNames[random.Next(FirstNames.Length)]} {LastNames[random.Next(LastNames.Length)]}";
                var contact = new Contact
                {
                    FullName = fullName,
                    PhoneNumber = $"+5730{random.Next(0, 6)}{random.Next(1000000, 9999999)}",
                    Email = $"{Slug(fullName)}{i}@example.com",
                    CustomContext = demo.Context,
                    CampaignId = campaign.Id,
                    CreatedAt = campaign.CreatedAt,
                };

                var duration = TimeSpan.FromSeconds(random.Next(45, 260));
                var session = BuildSession(random, campaign.Id, contact, demo.Agent, cursor, duration);
                cursor = session.EndedAt!.Value.AddMinutes(random.Next(2, 9));

                campaign.Contacts.Add(contact);
                campaign.Sessions.Add(session);
            }

            campaign.CompletedAt = cursor;
            campaign.UpdatedAt = cursor;
            context.Campaigns.Add(campaign);
        }
    }

    private static Session BuildSession(
        Random random, Guid campaignId, Contact contact, Agent agent, DateTime startedAt, TimeSpan duration)
    {
        var roll = random.NextDouble();
        var isClinic = agent.Name.Contains("Clínica");

        // Reparto aproximado: 70 % completadas, 18 % transferidas a un humano, 12 % fallidas
        var (status, intention) = roll switch
        {
            < 0.12 => (SessionStatus.Failed, IntentionType.Unknown),
            < 0.30 => (SessionStatus.Transferred, IntentionType.NeedsHuman),
            < 0.52 => (SessionStatus.Completed, isClinic ? IntentionType.Satisfied : IntentionType.Closed),
            < 0.75 => (SessionStatus.Completed, IntentionType.Interested),
            < 0.88 => (SessionStatus.Completed, IntentionType.Objection),
            _ => (SessionStatus.Completed, IntentionType.Satisfied),
        };

        var session = new Session
        {
            CampaignId = campaignId,
            ContactId = contact.Id,
            Status = status,
            DetectedIntention = intention,
            StartedAt = startedAt,
            EndedAt = startedAt + duration,
            CreatedAt = startedAt,
            UpdatedAt = startedAt + duration,
            WasEscalated = status == SessionStatus.Transferred,
            EscalationReason = status switch
            {
                SessionStatus.Transferred => "El cliente pidió hablar con un asesor",
                SessionStatus.Failed => "El contacto no respondió",
                _ => string.Empty,
            },
        };

        if (status != SessionStatus.Failed)
        {
            var firstName = contact.FullName.Split(' ')[0];
            var lines = Conversation(isClinic, intention, firstName);
            for (var i = 0; i < lines.Length; i++)
            {
                session.Messages.Add(new Message
                {
                    SessionId = session.Id,
                    Role = i % 2 == 0 ? "user" : "assistant",
                    Content = lines[i],
                    TokensUsed = i % 2 == 0 ? 0 : random.Next(40, 120),
                    CreatedAt = startedAt.AddSeconds(duration.TotalSeconds * i / lines.Length),
                });
            }
            session.MessageCount = lines.Length;
        }

        return session;
    }

    private static string[] Conversation(bool isClinic, IntentionType intention, string name) =>
        (isClinic, intention) switch
        {
            (true, IntentionType.NeedsHuman) =>
            [
                $"Hola, soy {name}. Tengo un dolor fuerte desde ayer, ¿puedo hablar con alguien?",
                "Lamento que te sientas así. Te comunico de inmediato con una persona de la clínica."
            ],
            (true, IntentionType.Objection) =>
            [
                $"Hola, soy {name}. Esa semana no puedo asistir.",
                "Entiendo. ¿Te sirve el lunes siguiente a las 9:00 a. m.?",
                "No por ahora, prefiero llamar yo más adelante.",
                "Claro, quedo atenta. Puedes reagendar cuando quieras por este mismo canal."
            ],
            (true, _) =>
            [
                $"Hola, soy {name}. Sí, recibí el mensaje de la cita.",
                "¡Perfecto! Tu cita es el martes a las 10:30 a. m. ¿Confirmas tu asistencia?",
                "Sí, ahí estaré.",
                "Listo, tu cita quedó confirmada. Recuerda llegar 15 minutos antes."
            ],
            (false, IntentionType.NeedsHuman) =>
            [
                $"Hola, soy {name}. Quiero hablar con un supervisor sobre un cobro.",
                "Entiendo tu inquietud. Te transfiero con un asesor que revisará el cobro contigo."
            ],
            (false, IntentionType.Closed) =>
            [
                $"Hola, soy {name}. Me interesa el plan con más datos.",
                "¡Excelente elección! El plan Premium tiene 60 GB y llamadas ilimitadas por $59.900 al mes.",
                "Me parece bien, ¿cómo lo activo?",
                "Ya quedó agendada la activación para mañana. Te llegará la confirmación por SMS."
            ],
            (false, IntentionType.Objection) =>
            [
                $"Hola, soy {name}. La verdad ahora no me interesa cambiar de plan.",
                "Entiendo. ¿Te gustaría que te contacte el próximo mes con una promoción?",
                "No, gracias."
            ],
            _ =>
            [
                $"Hola, soy {name}. Cuéntame qué opciones tienen.",
                "Con gusto. Según tu consumo, el plan Plus con 30 GB por $39.900 te ahorraría dinero.",
                "Suena bien, déjame pensarlo y te confirmo."
            ],
        };

    private static string Slug(string name) =>
        name.ToLowerInvariant()
            .Replace(" ", ".").Replace("á", "a").Replace("é", "e").Replace("í", "i")
            .Replace("ó", "o").Replace("ú", "u").Replace("ñ", "n");
}
