// Convierte output/demo.webm en los medios del README y del portafolio, usando las marcas de
// output/markers.json:
//   docs/media/demo.mp4     recorrido completo en H.264 (< 10 MB)
//   docs/media/demo.gif     15 a 20 s de momentos destacados (< 8 MB)
//   output/loop.webm + .mp4 clip en bucle de 20 s, 1280x800, sin audio (< 2 MB cada uno)
// Usa el ffmpeg del PATH y, si no hay, la imagen de Docker linuxserver/ffmpeg.

import { execFileSync, spawnSync } from 'node:child_process'
import { mkdir, readFile, stat } from 'node:fs/promises'
import path from 'node:path'
import { fileURLToPath } from 'node:url'

const MAX_MP4_MB = 10
const MAX_GIF_MB = 8
const MAX_LOOP_MB = 2
const FFMPEG_IMAGE = 'linuxserver/ffmpeg:8.0.1'

const here = path.dirname(fileURLToPath(import.meta.url))
const repoRoot = path.resolve(here, '../..')
const rel = (file) => path.relative(repoRoot, file).split(path.sep).join('/')

const outputDir = path.join(here, 'output')
const input = path.join(outputDir, 'demo.webm')
const mediaDir = path.join(repoRoot, 'docs', 'media')
const mp4 = path.join(mediaDir, 'demo.mp4')
const gif = path.join(mediaDir, 'demo.gif')
const loopWebm = path.join(outputDir, 'loop.webm')
const loopMp4 = path.join(outputDir, 'loop.mp4')

const markers = JSON.parse(await readFile(path.join(outputDir, 'markers.json'), 'utf8'))
const at = (name) => {
  const marker = markers.find((m) => m.name === name)
  if (!marker) throw new Error(`Falta la marca "${name}" en markers.json`)
  return marker.at
}

// [marca, desde (s después de la marca), duración (s)]
const gifHighlights = [
  ['agent-prompt', 0.3, 2.2], // asistente del agente
  ['chat', 2.8, 5.0], // respuesta en streaming
  ['csv-imported', -0.6, 2.2], // importación del CSV
  ['monitor', 1.5, 4.6], // sesiones que llegan en vivo
  ['transcript', 0.0, 2.2], // transcripción generada por Gemini
  ['analytics', 0.3, 2.8], // dashboard
] // 19 s

const loopHighlights = [
  ['chat', 2.8, 6.0],
  ['csv-imported', -0.6, 2.4],
  ['monitor', 1.5, 5.2],
  ['transcript', 0.0, 2.4],
  ['analytics', 0.3, 4.0],
] // 20 s

const hasLocalFfmpeg = spawnSync('ffmpeg', ['-version'], { stdio: 'ignore' }).status === 0

function ffmpeg(args) {
  const common = ['-hide_banner', '-loglevel', 'error', '-y']
  if (hasLocalFfmpeg) {
    execFileSync('ffmpeg', [...common, ...args], { cwd: repoRoot, stdio: 'inherit' })
  } else {
    execFileSync('docker', ['run', '--rm', '-v', `${repoRoot}:/work`, '-w', '/work', FFMPEG_IMAGE, ...common, ...args], {
      stdio: 'inherit',
      env: { ...process.env, MSYS_NO_PATHCONV: '1' },
    })
  }
}

const sizeMb = async (file) => (await stat(file)).size / 1024 / 1024
const total = (cuts) => cuts.reduce((sum, [, , duration]) => sum + duration, 0)

// Recorta los momentos destacados y los une en una sola pista de video [cut]
function cutsFilter(cuts) {
  const trims = cuts.map(([name, offset, duration], i) =>
    `[0:v]trim=start=${Math.max(0, at(name) + offset).toFixed(2)}:duration=${duration},setpts=PTS-STARTPTS[c${i}]`)
  const concat = `${cuts.map((_, i) => `[c${i}]`).join('')}concat=n=${cuts.length}:v=1:a=0[cut]`
  return [...trims, concat]
}

await mkdir(mediaDir, { recursive: true })

// MP4 completo: H.264 + yuv420p (se reproduce en cualquier navegador) y faststart
for (const crf of [22, 25, 28, 31]) {
  ffmpeg([
    '-i', rel(input),
    '-c:v', 'libx264', '-preset', 'slow', '-crf', String(crf), '-tune', 'stillimage',
    '-pix_fmt', 'yuv420p', '-movflags', '+faststart', '-an',
    rel(mp4),
  ])
  const size = await sizeMb(mp4)
  console.log(`demo.mp4: CRF ${crf}, ${size.toFixed(1)} MB`)
  if (size < MAX_MP4_MB) break
}

// GIF: paleta propia (stats_mode=diff da más peso a lo que cambia) y dithering ordenado,
// que comprime mejor que el de difusión
console.log(`GIF: ${gifHighlights.length} cortes, ${total(gifHighlights).toFixed(1)} s`)
for (const [width, fps] of [[1000, 12], [920, 12], [860, 10], [760, 10]]) {
  const filter = [
    ...cutsFilter(gifHighlights),
    `[cut]fps=${fps},scale=${width}:-1:flags=lanczos,split[a][b]`,
    '[a]palettegen=max_colors=256:stats_mode=diff[palette]',
    '[b][palette]paletteuse=dither=bayer:bayer_scale=4:diff_mode=rectangle',
  ].join(';')

  ffmpeg(['-i', rel(input), '-filter_complex', filter, '-loop', '0', rel(gif)])
  const size = await sizeMb(gif)
  console.log(`demo.gif: ${width}px, ${fps} fps, ${size.toFixed(1)} MB`)
  if (size < MAX_GIF_MB) break
}

// Clip en bucle para la ficha del portafolio: 1280x800 (misma proporción que 1440x900), sin audio
console.log(`Clip: ${loopHighlights.length} cortes, ${total(loopHighlights).toFixed(1)} s`)
const loopFilter = [...cutsFilter(loopHighlights), '[cut]fps=30,scale=1280:800:flags=lanczos,format=yuv420p[out]'].join(';')

for (const crf of [34, 38, 42, 46]) {
  ffmpeg([
    '-i', rel(input), '-filter_complex', loopFilter, '-map', '[out]',
    '-c:v', 'libvpx-vp9', '-crf', String(crf), '-b:v', '0', '-row-mt', '1', '-deadline', 'good', '-an',
    rel(loopWebm),
  ])
  const size = await sizeMb(loopWebm)
  console.log(`loop.webm: CRF ${crf}, ${size.toFixed(2)} MB`)
  if (size < MAX_LOOP_MB) break
}

for (const crf of [26, 29, 32, 35]) {
  ffmpeg([
    '-i', rel(input), '-filter_complex', loopFilter, '-map', '[out]',
    '-c:v', 'libx264', '-preset', 'slow', '-crf', String(crf), '-tune', 'stillimage',
    '-movflags', '+faststart', '-an',
    rel(loopMp4),
  ])
  const size = await sizeMb(loopMp4)
  console.log(`loop.mp4: CRF ${crf}, ${size.toFixed(2)} MB`)
  if (size < MAX_LOOP_MB) break
}

const sizes = {
  mp4: [await sizeMb(mp4), MAX_MP4_MB],
  gif: [await sizeMb(gif), MAX_GIF_MB],
  'loop.webm': [await sizeMb(loopWebm), MAX_LOOP_MB],
  'loop.mp4': [await sizeMb(loopMp4), MAX_LOOP_MB],
}
const over = Object.entries(sizes).filter(([, [size, max]]) => size >= max)
if (over.length) {
  throw new Error(`Tamaños fuera de límite: ${over.map(([n, [s]]) => `${n} ${s.toFixed(1)} MB`).join(', ')}`)
}
console.log(`Listo: ${rel(mp4)}, ${rel(gif)}, ${rel(loopWebm)} y ${rel(loopMp4)}`)
