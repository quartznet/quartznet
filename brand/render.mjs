// Renders every Quartz.NET logo asset from the one drawing of the mark.
//
//   node brand/render.mjs
//
// Needs Node.js 22 or later, for its built-in WebSocket, and Microsoft Edge or Google Chrome. The script
// looks for either in its usual install folders; set BROWSER to the browser's executable when it is somewhere
// else. There is nothing to install and nothing in the build: the browser draws each PNG over the DevTools
// protocol, at its exact pixel size, and the script writes the .ico itself.
//
// The mark's paths come from src/Quartz.Dashboard/wwwroot/img/quartz-mark.svg, the dashboard's mark, which is
// the drawing every asset shares (BrandMarkTest holds the committed SVGs to it). The wordmark's letters are
// drawn here, as paths: they echo the geometric capitals of the original QUARTZ logo, at the ring's weight, and
// depend on no font. What the script writes, and where each file goes, is listed in brand/README.md.

import { spawn } from 'node:child_process'
import { existsSync, mkdtempSync, readFileSync, rmSync, writeFileSync } from 'node:fs'
import { tmpdir } from 'node:os'
import path from 'node:path'
import process from 'node:process'
import { fileURLToPath } from 'node:url'

const root = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..')
const at = (...parts) => path.join(root, ...parts)

// The two themes, as the dashboard's tokens have them: the ring is --qz-color-text, the hand --qz-color-brand.
const LIGHT = { ink: '#101828', brand: '#009c49' }
const DARK = { ink: '#e7eaef', brand: '#2eb964' }

// The tile behind the mark wherever the page under an icon is unknown: nuget.org and Visual Studio in either
// theme, a GitHub avatar, a home screen. White, so the mark reads as it does on a light page.
const TILE = '#ffffff'
// The social preview's background: a very light neutral, the dashboard's light page colour.
const CARD = '#f5f6f8'

// ---------------------------------------------------------------------------------------------------------------
// The mark

// Git may check the file out with CRLF; every file written here has LF.
const markFile = readFileSync(at('src', 'Quartz.Dashboard', 'wwwroot', 'img', 'quartz-mark.svg'), 'utf8').replace(/\r\n/g, '\n')
// The ring, the arrow and the hand's group, one element a line, each indented by two spaces in the file.
const markLines = markFile
    .slice(markFile.indexOf('</style>') + '</style>'.length, markFile.lastIndexOf('</svg>'))
    .split('\n')
    .filter(line => line.trim().length > 0)
    .map(line => line.replace(/^ {2}/, ''))

// The mark's extent on its 48-unit grid: the ring from 2, the tail to 46.5.
const MARK_MIN = 2
const MARK_MAX = 46.5

/** The mark in one theme's colours, with no stylesheet: presentation attributes read everywhere. */
function mark(theme, { detail = true, transform } = {}) {
    const lines = markLines
        // Small, the return arrow and the ticks blur into the ring: the Q and its hand say it.
        .filter(line => detail || !line.includes('class="qz-brand-mark-detail"'))
        .map(line => line.replace('<g class="qz-brand-mark-hand">', `<g class="qz-brand-mark-hand" color="${theme.brand}">`))
    return `<g class="qz-brand-mark" color="${theme.ink}"${transform ? ` transform="${transform}"` : ''}>\n`
        + lines.map(line => '  ' + line).join('\n')
        + '\n</g>'
}

// ---------------------------------------------------------------------------------------------------------------
// The wordmark: geometric capitals as tall as the ring (y 2 to 45), drawn at the ring's 5-unit weight.

const CAP_TOP = 2
const CAP_BOTTOM = 45
const W = 5
const HALF = W / 2
const n = value => Number(value.toFixed(2)).toString()

const rect = (x, y, width, height) => `M${n(x)} ${n(y)}h${n(width)}v${n(height)}h${n(-width)}z`

/** A band of weight W between two points on the cap line and the baseline, as a parallelogram. */
function diagonal(xTop, xBottom, leaning) {
    // The horizontal width that gives the band a perpendicular weight of W.
    const height = CAP_BOTTOM - CAP_TOP
    let across = W
    for (let i = 0; i < 20; i++) {
        const run = Math.abs(xBottom - xTop) - across
        across = W * Math.hypot(run, height) / height
    }

    return leaning === 'right'
        ? `M${n(xTop)} ${CAP_TOP}h${n(across)}L${n(xBottom)} ${CAP_BOTTOM}h${n(-across)}z`
        : `M${n(xTop - across)} ${CAP_TOP}h${n(across)}L${n(xBottom + across)} ${CAP_BOTTOM}h${n(-across)}z`
}

const LETTERS = {
    U: { width: 28, draw: x => {
        const r = (28 - W) / 2
        return { stroke: `M${n(x + HALF)} ${CAP_TOP}V${n(CAP_BOTTOM - HALF - r)}A${n(r)} ${n(r)} 0 0 0 ${n(x + 28 - HALF)} ${n(CAP_BOTTOM - HALF - r)}V${CAP_TOP}` }
    } },
    A: { width: 28, draw: x => {
        const r = (28 - W) / 2
        return { stroke: `M${n(x + HALF)} ${CAP_BOTTOM}V${n(CAP_TOP + HALF + r)}A${n(r)} ${n(r)} 0 0 1 ${n(x + 28 - HALF)} ${n(CAP_TOP + HALF + r)}V${CAP_BOTTOM}`
            + `M${n(x + HALF)} 27H${n(x + 28 - HALF)}` }
    } },
    R: { width: 27, draw: x => {
        const right = x + 27 - HALF
        const r = 8
        const middle = 24
        return { stroke: `M${n(x + HALF)} ${CAP_BOTTOM}V${n(CAP_TOP + HALF)}H${n(right - r)}A${r} ${r} 0 0 1 ${n(right)} ${n(CAP_TOP + HALF + r)}`
            + `V${n(middle - r)}A${r} ${r} 0 0 1 ${n(right - r)} ${middle}H${n(x + HALF)}`
            + `M${n(right - r)} ${middle}A${r} ${r} 0 0 1 ${n(right)} ${middle + r}V${CAP_BOTTOM}` }
    } },
    T: { width: 30, draw: x => ({ fill: rect(x, CAP_TOP, 30, W) + rect(x + 15 - HALF, CAP_TOP, W, CAP_BOTTOM - CAP_TOP) }) },
    Z: { width: 27, draw: x => ({ fill: rect(x, CAP_TOP, 27, W) + rect(x, CAP_BOTTOM - W, 27, W) + diagonal(x + 27, x, 'left') }) },
    N: { width: 29, draw: x => ({ fill: rect(x, CAP_TOP, W, CAP_BOTTOM - CAP_TOP) + rect(x + 29 - W, CAP_TOP, W, CAP_BOTTOM - CAP_TOP) + diagonal(x, x + 29, 'right') }) },
    E: { width: 24, draw: x => ({ fill: rect(x, CAP_TOP, W, CAP_BOTTOM - CAP_TOP) + rect(x, CAP_TOP, 24, W) + rect(x, 21, 22, W) + rect(x, CAP_BOTTOM - W, 24, W) }) },
    '.': { width: W, draw: x => ({ fill: rect(x, CAP_BOTTOM - W, W, W) }) },
}

// The space before each letter, set by eye: open sides (T, Z, the dot) sit closer.
const SPACE_BEFORE = { U: 6, A: 7, R: 7, T: 5, Z: 5, '.': 4, N: 5, E: 7 }

/** The lockup: the mark as the Q, then the letters. Returns its SVG body and its width on the 48-unit grid. */
function lockup(theme, text) {
    let x = MARK_MAX
    const strokes = []
    const fills = []
    for (const letter of text) {
        x += SPACE_BEFORE[letter]
        const drawn = LETTERS[letter].draw(x)
        if (drawn.stroke) strokes.push(drawn.stroke)
        if (drawn.fill) fills.push(drawn.fill)
        x += LETTERS[letter].width
    }

    const body = mark(theme) + '\n'
        + `<g class="qz-brand-wordmark" color="${theme.ink}">\n`
        + `  <path fill="none" stroke="currentColor" stroke-width="${W}" d="${strokes.join('')}"/>\n`
        + `  <path fill="currentColor" d="${fills.join('')}"/>\n`
        + '</g>'
    return { body, width: x }
}

// ---------------------------------------------------------------------------------------------------------------
// The compositions

const indent = (text, by = '  ') => text.split('\n').map(line => by + line).join('\n')

function svg(width, height, body, { viewBox = `0 0 ${width} ${height}`, title = 'Quartz.NET' } = {}) {
    return `<svg xmlns="http://www.w3.org/2000/svg" width="${n(width)}" height="${n(height)}" viewBox="${viewBox}" role="img" aria-label="${title}">\n`
        + `  <title>${title}</title>\n`
        + indent(body) + '\n'
        + '</svg>\n'
}

/** The mark alone, in one theme, on nothing: the docs' navigation bar. */
const markSvg = theme => svg(48, 48, mark(theme))

/** The QUARTZ lockup, in one theme, on nothing: the docs' hero. */
function logoSvg(theme, text = 'UARTZ') {
    const { body, width } = lockup(theme, text)
    const left = MARK_MIN - 1
    const right = width + 1
    return svg(right - left, 48, body, { viewBox: `${n(left)} 0 ${n(right - left)} 48` })
}

/**
 * The mark centred on a tile. `fill` is the share of the tile the mark's extent takes; `radius` the share of its
 * side the corners round by, none for a tile a platform crops (an avatar, an iOS icon).
 */
function tileSvg(size, { fill, radius = 0, detail = true, background = TILE }) {
    const extent = MARK_MAX - MARK_MIN
    const scale = fill * size / extent
    const offset = size / 2 - scale * (MARK_MIN + extent / 2)
    const tile = radius > 0
        ? `<rect width="${size}" height="${size}" rx="${n(radius * size)}" fill="${background}"/>`
        : `<rect width="${size}" height="${size}" fill="${background}"/>`
    return svg(size, size, tile + '\n' + mark(LIGHT, { detail, transform: `translate(${n(offset)} ${n(offset)}) scale(${n(scale)})` }))
}

/** The social preview: the QUARTZ.NET lockup centred on the light card. */
function socialSvg() {
    const width = 1280
    const height = 640
    const { body, width: lockupWidth } = lockup(LIGHT, 'UARTZ.NET')
    const extent = lockupWidth - MARK_MIN
    const scale = 0.66 * width / extent
    const x = width / 2 - scale * (MARK_MIN + extent / 2)
    const y = height / 2 - scale * ((MARK_MIN + 45) / 2)
    return svg(width, height, `<rect width="${width}" height="${height}" fill="${CARD}"/>\n`
        + `<g transform="translate(${n(x)} ${n(y)}) scale(${n(scale)})">\n${indent(body)}\n</g>`)
}

// The icons drawn on a tile, and how large the mark is on each.
const NUGET = { fill: 0.68, radius: 0.2 }
const FAVICON = { fill: 0.84, radius: 0.16 }
const HOME_SCREEN = { fill: 0.62 }
const AVATAR = { fill: 0.64 }

// ---------------------------------------------------------------------------------------------------------------
// The browser

function findBrowser() {
    const candidates = [
        process.env.BROWSER,
        'C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe',
        'C:/Program Files/Microsoft/Edge/Application/msedge.exe',
        'C:/Program Files/Google/Chrome/Application/chrome.exe',
        '/Applications/Microsoft Edge.app/Contents/MacOS/Microsoft Edge',
        '/Applications/Google Chrome.app/Contents/MacOS/Google Chrome',
        '/usr/bin/microsoft-edge',
        '/usr/bin/google-chrome',
        '/usr/bin/chromium',
        '/usr/bin/chromium-browser',
    ]
    const found = candidates.find(candidate => candidate && existsSync(candidate))
    if (!found) {
        throw new Error('No Edge or Chrome found: set BROWSER to the executable of either.')
    }

    return found
}

async function openBrowser() {
    const profile = mkdtempSync(path.join(tmpdir(), 'quartz-brand-'))
    const child = spawn(findBrowser(), [
        '--headless=new', '--disable-gpu', '--hide-scrollbars', '--no-first-run', '--no-default-browser-check',
        '--force-color-profile=srgb', '--remote-debugging-port=0', `--user-data-dir=${profile}`, 'about:blank',
    ], { stdio: ['ignore', 'ignore', 'pipe'] })

    const endpoint = await new Promise((resolve, reject) => {
        let seen = ''
        child.stderr.on('data', chunk => {
            seen += chunk
            const match = /DevTools listening on (ws:\/\/\S+)/.exec(seen)
            if (match) resolve(match[1])
        })
        child.on('exit', code => reject(new Error(`The browser exited (${code}) before it listened: ${seen}`)))
    })

    const socket = new WebSocket(endpoint)
    await new Promise((resolve, reject) => {
        socket.addEventListener('open', resolve, { once: true })
        socket.addEventListener('error', reject, { once: true })
    })

    let next = 0
    const waiting = new Map()
    socket.addEventListener('message', event => {
        const message = JSON.parse(event.data)
        if (message.id !== undefined && waiting.has(message.id)) {
            const { resolve, reject } = waiting.get(message.id)
            waiting.delete(message.id)
            if (message.error) reject(new Error(`${message.error.message} (${message.error.code})`))
            else resolve(message.result)
        }
    })

    const send = (method, params = {}, sessionId) => new Promise((resolve, reject) => {
        const id = ++next
        waiting.set(id, { resolve, reject })
        socket.send(JSON.stringify({ id, method, params, sessionId }))
    })

    const { targetId } = await send('Target.createTarget', { url: 'about:blank' })
    const { sessionId } = await send('Target.attachToTarget', { targetId, flatten: true })
    const page = (method, params) => send(method, params, sessionId)
    await page('Page.enable')
    await page('Emulation.setDefaultBackgroundColorOverride', { color: { r: 0, g: 0, b: 0, a: 0 } })
    const { frameTree } = await page('Page.getFrameTree')

    return {
        /** The SVG drawn at exactly width × height pixels, as PNG bytes; transparent where it draws nothing. */
        async render(svgText, width, height) {
            await page('Emulation.setDeviceMetricsOverride', { width, height, deviceScaleFactor: 1, mobile: false })
            const sized = svgText.replace(/width="[^"]*" height="[^"]*"/, `width="${width}" height="${height}"`)
            await page('Page.setDocumentContent', {
                frameId: frameTree.frame.id,
                html: `<!doctype html><html><head><style>html,body{margin:0;background:transparent}svg{display:block}</style></head><body>${sized}</body></html>`,
            })
            // Two frames, so the content set above is the content painted.
            await page('Runtime.evaluate', {
                expression: 'new Promise(done => requestAnimationFrame(() => requestAnimationFrame(done)))',
                awaitPromise: true,
            })
            const { data } = await page('Page.captureScreenshot', {
                format: 'png',
                clip: { x: 0, y: 0, width, height, scale: 1 },
                captureBeyondViewport: false,
            })
            return Buffer.from(data, 'base64')
        },
        async close() {
            socket.close()
            child.kill()
            await new Promise(resolve => child.once('exit', resolve))
            rmSync(profile, { recursive: true, force: true })
        },
    }
}

/** An .ico of PNG frames, which every browser and Windows since Vista read. */
function ico(frames) {
    const header = Buffer.alloc(6 + 16 * frames.length)
    header.writeUInt16LE(0, 0)
    header.writeUInt16LE(1, 2)
    header.writeUInt16LE(frames.length, 4)
    let offset = header.length
    frames.forEach(({ size, png }, i) => {
        const entry = 6 + 16 * i
        header.writeUInt8(size >= 256 ? 0 : size, entry)
        header.writeUInt8(size >= 256 ? 0 : size, entry + 1)
        header.writeUInt8(0, entry + 2)
        header.writeUInt8(0, entry + 3)
        header.writeUInt16LE(1, entry + 4)
        header.writeUInt16LE(32, entry + 6)
        header.writeUInt32LE(png.length, entry + 8)
        header.writeUInt32LE(offset, entry + 12)
        offset += png.length
    })
    return Buffer.concat([header, ...frames.map(frame => frame.png)])
}

// ---------------------------------------------------------------------------------------------------------------
// The assets

const written = []
function write(relative, content) {
    writeFileSync(at(...relative.split('/')), content)
    written.push(relative)
}

const docs = 'docs/_content'

// The SVGs, which are committed beside what they render to.
write(`${docs}/favicon.svg`, markFile)
write(`${docs}/quartz-mark.svg`, markSvg(LIGHT))
write(`${docs}/quartz-mark-dark.svg`, markSvg(DARK))
write(`${docs}/quartz-logo.svg`, logoSvg(LIGHT))
write(`${docs}/quartz-logo-dark.svg`, logoSvg(DARK))
write('brand/nuget-icon.svg', tileSvg(128, NUGET))
write('brand/github-avatar.svg', tileSvg(500, AVATAR))
write('brand/github-social-preview.svg', socialSvg())

const browser = await openBrowser()
try {
    const nuget = await browser.render(tileSvg(128, NUGET), 128, 128)
    write('src/quartz-logo-small.png', nuget)
    // The docs' old icon address, which pages elsewhere may still link to.
    write(`${docs}/quartz-logo-small.png`, nuget)

    const large = logoSvg(LIGHT)
    const ratio = Number(/viewBox="[^ ]+ 0 ([^ ]+) 48"/.exec(large)[1]) / 48
    const largeWidth = 1000
    const largeHeight = Math.round(largeWidth / ratio)
    const onWhite = large.replace('<title>Quartz.NET</title>\n', '<title>Quartz.NET</title>\n  <rect x="-1000" y="-1000" width="3000" height="3000" fill="#ffffff"/>\n')
    write(`${docs}/quartz-logo-large.png`, await browser.render(onWhite, largeWidth, largeHeight))

    const favicon = []
    for (const size of [16, 32, 48]) {
        favicon.push({ size, png: await browser.render(tileSvg(size, { ...FAVICON, detail: size >= 24 }), size, size) })
    }
    const favicons = ico(favicon)
    write(`${docs}/favicon.ico`, favicons)
    write('src/Quartz.Examples.AspNetCore/wwwroot/favicon.ico', favicons)

    write(`${docs}/apple-touch-icon.png`, await browser.render(tileSvg(180, HOME_SCREEN), 180, 180))
    write(`${docs}/icon-192.png`, await browser.render(tileSvg(192, HOME_SCREEN), 192, 192))
    write(`${docs}/icon-512.png`, await browser.render(tileSvg(512, HOME_SCREEN), 512, 512))

    write('brand/github-avatar.png', await browser.render(tileSvg(500, AVATAR), 500, 500))
    const social = await browser.render(socialSvg(), 1280, 640)
    write('brand/github-social-preview.png', social)
    write(`${docs}/social-preview.png`, social)
} finally {
    await browser.close()
}

for (const file of written) {
    console.log(file)
}
