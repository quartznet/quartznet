# Quartz.NET logo

One drawing of the mark, the Q-clock whose tail is the green hand, makes every logo file:
`src/Quartz.Dashboard/wwwroot/img/quartz-mark.svg`. `render.mjs` composes the rest from its paths and draws
the PNG and ICO files.

## Regenerate

```shell
node brand/render.mjs
```

You need Node.js 22 or later and Microsoft Edge or Google Chrome. Set `BROWSER` to the browser's executable
if it is not in its usual install folder. Nothing gets installed, and the build never runs the script. Run it
after changing the mark, then commit what it wrote. `BrandMarkTest` fails while a committed SVG draws other
paths than the dashboard's mark.

## Colours

| Part | Light | Dark |
| --- | --- | --- |
| Ring, Q, arrow, wordmark | `#101828` | `#e7eaef` |
| Hand and ticks | `#009c49` | `#2eb964` |
| Tile behind an icon | `#ffffff` | `#ffffff` |

These are the dashboard's `--qz-color-text` and `--qz-color-brand`. Each green holds 3:1 on its theme's
surfaces.

## Files

| File | What it is | Used by |
| --- | --- | --- |
| `src/quartz-logo-small.png` | 128 px icon on a white rounded tile | Every NuGet package (`PackageIcon`) |
| `docs/_content/quartz-mark.svg`, `quartz-mark-dark.svg` | The mark in light and dark colours | Docs header (`logo`, `logo_dark` in `docs/_data/theme.yml`) |
| `docs/_content/quartz-logo.svg`, `quartz-logo-dark.svg` | The QUARTZ lockup, the mark as its Q | Nothing here; kept because pages elsewhere link to them |
| `docs/_content/favicon.svg` | The dashboard's mark, coloured by `prefers-color-scheme` | Docs favicon |
| `docs/_content/favicon.ico` | 16, 32 and 48 px frames on a white tile | Browsers without SVG favicons |
| `docs/_content/apple-touch-icon.png` | 180 px, opaque | iOS home screen |
| `docs/_content/icon-192.png`, `icon-512.png` | Opaque | `manifest.json` (Android) |
| `docs/_content/social-preview.png` | The repository's social preview | The image of a shared link to the site |
| `docs/_content/quartz-logo-small.png`, `quartz-logo-large.png` | The NuGet icon, and the lockup on white | Nothing here; kept because pages elsewhere link to them |
| `src/Quartz.Examples.AspNetCore/wwwroot/favicon.ico` | The docs' `.ico` | The example app |
| `brand/github-social-preview.png` (`.svg`) | 1280 × 640, opaque, the QUARTZ.NET lockup on a light card | The repository's social preview, uploaded by hand |
| `brand/github-avatar.png` (`.svg`) | 500 × 500, opaque, the mark on the white tile; it stays inside GitHub's round crop | The organization's profile picture, uploaded by hand |
| `brand/nuget-icon.svg` | The source of the NuGet icon | |

## Uploading the GitHub images

GitHub has no API for these, so an owner uploads them.

- **Repository social preview:**
  1. Open the repository's **Settings → General**.
  2. Under **Social preview**, choose **Edit → Upload an image…** and pick `brand/github-social-preview.png`.
- **Organization profile picture:**
  1. Open the organization's **Settings → Profile** (`https://github.com/organizations/quartznet/settings/profile`).
  2. Under **Profile picture**, choose **Upload new picture**, pick `brand/github-avatar.png`, and keep the crop
     whole.
