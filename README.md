# VoiceAgent Studio

![Demo de VoiceAgent Studio: asistente de creación de un agente, chat en streaming con Gemini, importación de contactos CSV, monitor de campaña en vivo y dashboard de analítica](docs/media/demo.gif)

> Plataforma de agentes de IA conversacionales para campañas masivas.
> Proyecto de portafolio — .NET 8 + Angular 17 + Google Gemini + SignalR.

[![CI/CD](https://github.com/JoelJPerez/VoiceAgentStudio/actions/workflows/ci-cd.yml/badge.svg)](https://github.com/JoelJPerez/VoiceAgentStudio/actions)

---

## Demo

<!-- Pega aquí el enlace del video subido como adjunto de GitHub (docs/media/demo.mp4) -->

Recorrido completo (2 min): se crea un agente con el asistente de cuatro pasos y se activa, se conversa con él en el simulador con respuestas en streaming de Gemini, se crea una campaña, se importan contactos desde `sample-contacts.csv`, se sigue la ejecución en el monitor en vivo y se revisa una transcripción, y se cierra en el dashboard de analítica.

El video se graba con Playwright contra el stack de Docker Compose: ver [`tools/demo-video`](tools/demo-video/record.mjs).

---

## Stack técnico

| Capa | Tecnología |
|---|---|
| Frontend | Angular 17 (standalone), Angular Material, RxJS, Signals, Chart.js, SignalR client |
| Backend | .NET 8, ASP.NET Core, Clean Architecture |
| Base de datos | SQL Server 2022, Entity Framework Core 8 |
| IA | Google Gemini 3.5 Flash-Lite — interfaz proveedor-agnóstica (`IAiProvider`) |
| Tiempo real | SignalR: chat en streaming y monitor de campañas en vivo |
| Auth | JWT Bearer Tokens |
| Infra | Docker, Docker Compose, nginx, GitHub Actions CI/CD |

---

## Inicio rápido (con Docker)

```bash
# 1. Clonar el repositorio
git clone https://github.com/JoelJPerez/VoiceAgentStudio.git
cd VoiceAgentStudio

# 2. Configurar la API key de Gemini
cp .env.example .env
# Edita .env y agrega tu GEMINI_API_KEY

# 3. Levantar todo
docker compose up --build

# La app estará en:
# Frontend → http://localhost:4200
# API → http://localhost:5000
```

**Credenciales demo:** `admin@voiceagent.dev` / `Admin1234!`

La API key gratuita de Gemini se crea en [Google AI Studio](https://aistudio.google.com/apikey). Al arrancar con la base vacía se crean el usuario demo, dos agentes de ejemplo y tres campañas ya ejecutadas para que el dashboard tenga datos. Para empezar de cero: `docker compose down -v`.

---

## Desarrollo local (sin Docker)

### Backend

```bash
cd backend

# Restaurar paquetes
dotnet restore

# Aplicar migraciones (requiere SQL Server corriendo)
cd src/VoiceAgentStudio.API
dotnet ef database update --project ../VoiceAgentStudio.Infrastructure

# API key de Gemini como variable de entorno (nunca en appsettings)
export Gemini__ApiKey="<tu-api-key>"

# Correr la API
dotnet run
# Swagger → http://localhost:5000
```

### Crear una migración

```bash
cd backend
dotnet ef migrations add <Nombre> \
  --project src/VoiceAgentStudio.Infrastructure \
  --startup-project src/VoiceAgentStudio.API \
  --output-dir Persistence/Migrations
```

### Frontend

```bash
cd frontend

# Instalar dependencias
npm install

# Correr en modo desarrollo
ng serve
# App → http://localhost:4200
```

## CI/CD — GitHub Actions

Push o pull request a `master` → build del backend y del frontend. En cada push a `master` se publican además las imágenes Docker de la API y del frontend en GitHub Container Registry (`ghcr.io`).

No necesita secrets propios: usa el `GITHUB_TOKEN` del workflow.

---

## Estructura del proyecto

```
VoiceAgentStudio/
├── backend/
│   ├── src/
│   │   ├── VoiceAgentStudio.Domain/         # Entities, Enums (sin dependencias)
│   │   ├── VoiceAgentStudio.Application/    # Servicios, DTOs, Interfaces
│   │   ├── VoiceAgentStudio.Infrastructure/ # EF Core, JWT, BCrypt, proveedores IA, ejecución de campañas
│   │   └── VoiceAgentStudio.API/            # Controllers, hubs SignalR, Middleware, Program.cs
│   └── Dockerfile
├── frontend/
│   ├── src/app/
│   │   ├── core/          # Models, Services, Guards, Interceptors
│   │   └── features/      # Auth, Agents, Chat, Campaigns, Analytics
│   ├── Dockerfile
│   └── nginx.conf
├── .github/workflows/ci-cd.yml
├── sample-contacts.csv    # Contactos de ejemplo para importar en una campaña
└── docker-compose.yml
```

---

## API Endpoints

Todos los endpoints, salvo los de `/api/auth`, requieren el JWT en `Authorization: Bearer <token>`.

### Auth
| Method | Endpoint | Description |
|--------|----------|-------------|
| POST | `/api/auth/login` | Login → JWT token |
| POST | `/api/auth/register` | Registro de nuevo usuario |

### Agents
| Method | Endpoint | Description |
|--------|----------|-------------|
| GET | `/api/agents` | Listar mis agentes |
| GET | `/api/agents/{id}` | Detalle de un agente |
| POST | `/api/agents` | Crear agente |
| PUT | `/api/agents/{id}` | Actualizar agente |
| DELETE | `/api/agents/{id}` | Eliminar agente (soft delete) |
| PATCH | `/api/agents/{id}/toggle-status` | Activar/Desactivar |

### Campaigns
| Method | Endpoint | Description |
|--------|----------|-------------|
| GET | `/api/campaigns` | Listar campañas |
| GET | `/api/campaigns/{id}` | Detalle de una campaña |
| POST | `/api/campaigns` | Crear campaña |
| DELETE | `/api/campaigns/{id}` | Eliminar campaña |
| POST | `/api/campaigns/{id}/contacts/import` | Importar contactos desde CSV (`multipart/form-data`) |
| GET | `/api/campaigns/{id}/contacts` | Contactos de la campaña |
| POST | `/api/campaigns/{id}/start` | Lanzar la campaña (se ejecuta en segundo plano) |
| POST | `/api/campaigns/{id}/pause` | Pausar la campaña |
| GET | `/api/campaigns/{id}/sessions` | Sesiones de la campaña |
| GET | `/api/campaigns/sessions/{sessionId}` | Detalle de una sesión con sus mensajes |

### Analytics
| Method | Endpoint | Description |
|--------|----------|-------------|
| GET | `/api/analytics/dashboard` | KPIs, series de los gráficos y rendimiento por agente y por campaña |

### SignalR
| Hub | Métodos del cliente | Uso |
|-----|---------------------|-----|
| `/hubs/chat` | `JoinAgentSession`, `SendMessage` | Simulador de chat con respuesta en streaming |
| `/hubs/campaign-monitor` | `JoinCampaign`, `LeaveCampaign` | Monitor en vivo de las sesiones de una campaña |

---

## Sprints

- [x] **Sprint 1** — Fundamentos: Auth JWT, CRUD Agentes, Angular Material UI
- [x] **Sprint 2** — Chat Simulator con IA real (streaming de Gemini + SignalR)
- [x] **Sprint 3** — Campañas masivas, importar contactos CSV, monitor en vivo
- [x] **Sprint 4** — Analytics dashboard, reportes, Docker deploy

---

## Variables de entorno

Copia [`.env.example`](.env.example) a `.env`; Docker Compose lo lee al arrancar.

| Variable | Uso |
|---|---|
| `GEMINI_API_KEY` | API key de Google Gemini (obligatoria para el chat y las campañas) |
| `SA_PASSWORD` | Contraseña de `sa` en SQL Server |
| `JWT_SECRET` | Clave de firma de los JWT (mínimo 32 caracteres) |

> ⚠️ Nunca subas tu API key al repositorio. El archivo `.env` está en `.gitignore`.
