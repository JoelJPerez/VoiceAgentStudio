// Graba el recorrido de demostración del README contra el stack de Docker Compose.
//
//   docker compose down -v && docker compose up -d --build   (en la raíz: base limpia con datos demo)
//   npm install && npm run setup                              (una vez: Playwright y Chromium)
//   npm run record                                            → output/demo.webm y output/markers.json
//   npm run media                                             → docs/media/demo.mp4, docs/media/demo.gif
//                                                               y output/loop.webm + output/loop.mp4
//
// Necesita GEMINI_API_KEY en el .env de la raíz: el chat y la campaña usan Gemini de verdad.
// DEMO_URL cambia la URL base (por defecto http://localhost:4200).

import { chromium } from 'playwright'
import { mkdir, rm, rename, writeFile } from 'node:fs/promises'
import path from 'node:path'
import { fileURLToPath } from 'node:url'

const BASE_URL = process.env.DEMO_URL ?? 'http://localhost:4200'
const SIZE = { width: 1440, height: 900 }
const EMAIL = 'admin@voiceagent.dev'
const PASSWORD = 'Admin1234!'

const here = path.dirname(fileURLToPath(import.meta.url))
const repoRoot = path.resolve(here, '../..')
const outputDir = path.join(here, 'output')
const rawDir = path.join(outputDir, 'raw')
const csvFile = path.join(repoRoot, 'sample-contacts.csv')

const AGENT_NAME = 'Soporte Fibra Hogar'
const CAMPAIGN_NAME = 'Upgrade a fibra 500 Mbps'

// Playwright no graba el puntero: un cursor dibujado en la página sigue los eventos del mouse
// y hace un pulso en cada clic, para que se entienda qué se está tocando.
const cursorScript = () => {
  const install = () => {
    if (document.getElementById('demo-cursor')) return
    const style = document.createElement('style')
    style.textContent = `
      #demo-cursor { position: fixed; left: 0; top: 0; width: 26px; height: 26px; z-index: 2147483647;
        pointer-events: none; transition: transform 40ms linear; }
      #demo-cursor svg { filter: drop-shadow(0 1px 2px rgba(0,0,0,.45)); }
      #demo-cursor .pulse { position: absolute; left: -14px; top: -14px; width: 28px; height: 28px;
        border-radius: 50%; background: rgba(63,81,181,.35); transform: scale(0); opacity: 0; }
      #demo-cursor.down .pulse { animation: demo-pulse 450ms ease-out; }
      @keyframes demo-pulse { from { transform: scale(.4); opacity: 1 } to { transform: scale(1.6); opacity: 0 } }`
    document.head.appendChild(style)

    const cursor = document.createElement('div')
    cursor.id = 'demo-cursor'
    cursor.innerHTML = `<div class="pulse"></div>
      <svg width="26" height="26" viewBox="0 0 26 26"><path d="M3 2 L3 21 L8 16.5 L11.5 24 L14.5 22.6 L11 15.4 L18 15.4 Z"
        fill="#fff" stroke="#111" stroke-width="1.6" stroke-linejoin="round"/></svg>`
    const last = JSON.parse(sessionStorage.getItem('demo-cursor') ?? '[720,450]')
    cursor.style.transform = `translate(${last[0]}px, ${last[1]}px)`
    document.body.appendChild(cursor)

    document.addEventListener('mousemove', (event) => {
      cursor.style.transform = `translate(${event.clientX}px, ${event.clientY}px)`
      sessionStorage.setItem('demo-cursor', JSON.stringify([event.clientX, event.clientY]))
    }, true)
    document.addEventListener('mousedown', () => {
      cursor.classList.remove('down')
      void cursor.offsetWidth
      cursor.classList.add('down')
    }, true)
  }
  if (document.body) install()
  else document.addEventListener('DOMContentLoaded', install)
}

await rm(outputDir, { recursive: true, force: true })
await mkdir(rawDir, { recursive: true })

const browser = await chromium.launch()
const context = await browser.newContext({
  viewport: SIZE,
  deviceScaleFactor: 1,
  locale: 'es-CO',
  timezoneId: 'America/Bogota',
  recordVideo: { dir: rawDir, size: SIZE },
})
await context.addInitScript(cursorScript)

const page = await context.newPage()
page.setDefaultTimeout(20_000)
const startedAt = Date.now()

// Segundos de cada escena dentro del video: make-media.mjs arma el GIF y el clip con ellas
const markers = []
const mark = (name) => markers.push({ name, at: (Date.now() - startedAt) / 1000 })

const pause = (ms) => page.waitForTimeout(ms)

async function moveTo(locator) {
  await locator.scrollIntoViewIfNeeded()
  const box = await locator.boundingBox()
  if (!box) throw new Error(`Elemento sin posición: ${locator}`)
  await page.mouse.move(box.x + box.width / 2, box.y + box.height / 2, { steps: 28 })
}

async function click(locator, after = 500) {
  await moveTo(locator)
  await pause(220)
  await locator.click()
  await pause(after)
}

async function type(locator, text, { delay = 45, after = 300 } = {}) {
  await click(locator, 150)
  await locator.fill('')
  await locator.pressSequentially(text, { delay })
  await pause(after)
}

async function choose(field, option) {
  await click(field, 400)
  await click(page.getByRole('option', { name: option }), 400)
}

async function smoothScroll(deltaY, steps = 14) {
  for (let i = 0; i < steps; i++) {
    await page.mouse.wheel(0, deltaY / steps)
    await pause(35)
  }
}

const nav = (name) => page.locator('nav').getByRole('link', { name })
const card = (selector, name) => page.locator(selector).filter({ hasText: name })

// El chat sigue "escribiendo" mientras llegan los tokens; el campo se reactiva al terminar
async function chat(text) {
  const input = page.getByPlaceholder('Escribe un mensaje...')
  const done = '.assistant-bubble:not(.streaming)'
  const before = await page.locator(done).count()
  await type(input, text, { delay: 40, after: 250 })
  await page.keyboard.press('Enter')
  await page.waitForFunction(
    ([selector, count]) => document.querySelectorAll(selector).length > count,
    [done, before], { timeout: 60_000 })
  await pause(2200)
}

try {
  // 1. Login
  await page.goto(`${BASE_URL}/auth/login`)
  mark('login')
  await page.getByLabel('Correo electrónico').waitFor()
  await pause(900)
  await type(page.getByLabel('Correo electrónico'), EMAIL, { after: 200 })
  await type(page.getByLabel('Contraseña', { exact: true }), PASSWORD, { after: 300 })
  await click(page.locator('button[type="submit"]'), 200)

  // 2. Agentes y creación de uno nuevo con el asistente de cuatro pasos
  await page.getByRole('heading', { name: 'Agentes de IA' }).waitFor()
  await page.waitForLoadState('networkidle')
  mark('agents')
  await pause(1300)
  await click(page.getByRole('button', { name: /Nuevo agente/ }), 600)
  mark('agent-new')

  await type(page.getByLabel('Nombre del agente'), AGENT_NAME)
  await type(page.getByLabel('Descripción'), 'Atiende consultas de clientes de internet por fibra óptica.', { delay: 12 })
  await choose(page.getByLabel('Tono de comunicación'), 'Amigable')
  await click(page.getByRole('button', { name: /Siguiente/ }).filter({ visible: true }), 700)

  mark('agent-model')
  await moveTo(page.locator('mat-select[formcontrolname="modelName"]'))
  await pause(1100)
  await click(page.getByRole('button', { name: /Siguiente/ }).filter({ visible: true }), 700)

  mark('agent-prompt')
  await type(page.getByLabel('Prompt del sistema (System Prompt)'),
    'Eres Sofía, asesora de FibraNet. Ayudas a los clientes a elegir el plan de internet ideal y resuelves dudas de facturación. Responde en máximo dos oraciones, con calidez.',
    { delay: 4 })
  await type(page.getByLabel('Objetivo de la conversación'), 'Mejorar el plan del cliente a fibra de 500 Mbps', { delay: 12 })
  await type(page.getByLabel('Contexto de la empresa'),
    'FibraNet: planes de 300 Mbps por $79.900 y de 500 Mbps por $99.900 al mes. Instalación gratis.', { delay: 5 })
  await click(page.getByRole('button', { name: /Revisar y guardar/ }), 900)

  mark('agent-review')
  await pause(1500)
  await click(page.getByRole('button', { name: /Crear agente/ }), 300)

  // 3. Activar el agente nuevo (nace en borrador) y abrir el simulador
  await page.getByRole('heading', { name: 'Agentes de IA' }).waitFor()
  const agentCard = card('mat-card.agent-card', AGENT_NAME)
  await agentCard.waitFor()
  mark('agent-created')
  await pause(1300)
  await click(agentCard.locator('.card-menu-btn'), 500)
  await click(page.getByRole('menuitem', { name: /Activar/ }), 900)
  await click(agentCard.getByRole('link', { name: /Simular/ }), 300)

  // 4. Conversación en tiempo real (streaming por SignalR con Gemini)
  await page.getByText('Conectado').waitFor({ timeout: 30_000 })
  mark('chat')
  await pause(1200)
  await chat('Hola, tengo el plan de 300 Mbps y en las noches el internet se pone lento.')
  mark('chat-2')
  await chat('¿Cuánto cuesta pasarme al de 500 Mbps y cuándo lo instalan?')

  // 5. Campaña: crear, importar CSV, iniciar
  await click(nav('Campañas'), 300)
  await page.getByRole('heading', { name: 'Campañas', exact: true }).waitFor()
  await page.waitForLoadState('networkidle')
  mark('campaigns')
  await pause(1400)
  await click(page.getByRole('button', { name: /Nueva campaña/ }), 500)
  await type(page.getByLabel('Nombre de la campaña'), CAMPAIGN_NAME)
  await type(page.getByLabel('Descripción'), 'Ofrecer el plan de 500 Mbps a clientes con alto consumo.', { delay: 12 })
  await choose(page.getByLabel('Agente de IA'), /Agente de Ventas - Telco/)
  await click(page.getByRole('button', { name: 'Crear campaña' }), 800)

  const campaignCard = card('mat-card.campaign-card', CAMPAIGN_NAME)
  await campaignCard.waitFor()
  mark('campaign-created')
  await campaignCard.scrollIntoViewIfNeeded()
  await pause(900)
  // El input de archivo está oculto: se apunta a la etiqueta "CSV" y se carga el archivo directo
  await moveTo(campaignCard.locator('label.import-btn'))
  await pause(400)
  await page.mouse.down()
  await page.mouse.up()
  await campaignCard.locator('input[type="file"]').setInputFiles(csvFile)
  await campaignCard.locator('.stat-value').first().filter({ hasText: /^[1-9]/ }).waitFor()
  mark('csv-imported')
  await pause(1800)
  await click(campaignCard.getByRole('button', { name: /Iniciar/ }), 900)
  await click(campaignCard.getByRole('link', { name: /Monitor/ }), 300)

  // 6. Monitor en vivo: las sesiones llegan por SignalR mientras Gemini atiende a cada contacto
  await page.locator('.live-indicator.live').waitFor()
  mark('monitor')
  await pause(2500)
  await page.mouse.move(900, 330, { steps: 30 })
  await page.getByText('Progreso: 100%').waitFor({ timeout: 150_000 })
  mark('monitor-done')
  await pause(2000)
  const transcriptButton = page.getByRole('button', { name: /Ver transcripción/ }).first()
  await click(transcriptButton, 600)
  await page.locator('.transcript-msg').first().waitFor()
  mark('transcript')
  await pause(3200)
  await click(page.locator('.close-btn'), 600)

  // 7. Dashboard de analítica
  await click(nav('Analytics'), 300)
  await page.getByRole('heading', { name: 'Analytics' }).waitFor()
  await page.waitForLoadState('networkidle')
  await pause(800)
  mark('analytics')
  await pause(2600)
  await page.mouse.move(720, 520, { steps: 30 })
  await smoothScroll(480, 18)
  mark('analytics-charts')
  await pause(2800)
  await smoothScroll(620, 18)
  mark('analytics-tables')
  await pause(2800)
  await smoothScroll(-1100, 22)
  await pause(1500)
  mark('end')
} catch (error) {
  // Captura de la pantalla donde falló, para depurar el recorrido
  await page.screenshot({ path: path.join(outputDir, 'error.png') }).catch(() => {})
  throw error
} finally {
  const video = page.video()
  await context.close()
  await browser.close()
  if (video) await rename(await video.path(), path.join(outputDir, 'demo.webm'))
  await writeFile(path.join(outputDir, 'markers.json'), JSON.stringify(markers, null, 2))
  await rm(rawDir, { recursive: true, force: true })
}

console.log(`Video: ${path.join(outputDir, 'demo.webm')} (${markers.at(-1)?.at.toFixed(1)} s)`)
