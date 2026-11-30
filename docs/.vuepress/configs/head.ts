import type { HeadConfig } from '@vuepress/core'

// The icons brand/render.mjs draws. A browser with SVG favicons takes favicon.svg, which follows its light or dark
// theme; one without takes the .ico, whose tile reads on either. The .ico says sizes="32x32" so that Chrome does not
// prefer it to the SVG. iOS takes the apple-touch-icon, and Android the manifest's icons.
export const head: HeadConfig[] = [
    ['link', {rel: "icon", href: "/favicon.ico", sizes: "32x32"}],
    ['link', {rel: "icon", href: "/favicon.svg", type: "image/svg+xml"}],
    ['link', {rel: "apple-touch-icon", href: "/apple-touch-icon.png"}],
    ['link', {rel: "manifest", href: "/manifest.json"}],
    ['meta', {name: "theme-color", content: "#ffffff"}],
    ["script",
        {
            "data-ad-client": "ca-pub-2642923360660292",
            async: true,
            src: "https://pagead2.googlesyndication.com/pagead/js/adsbygoogle.js"
        }
    ]
];
