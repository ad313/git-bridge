const { chromium } = require('playwright-core')
const path = require('node:path'),
  fs = require('node:fs')
process.chdir(path.resolve(__dirname, '..'))
;(async () => {
  const browser = await chromium.launch({ channel: 'chrome' })
  try {
    const page = await browser.newPage({
      viewport: { width: 1200, height: 900 },
    })
    const folder = 'output/playwright/'
    const names = fs
      .readdirSync('../P0/' + folder)
      .filter((s) => s.endsWith('.png'))
      .sort()
    for (let i = 0; i < names.length; i += 2) {
      let html =
        '<style>body{margin:0;background:#e6edf5;color:#183c60;font:16px Segoe UI;display:grid;grid-template-columns:1fr 1fr;gap:10px;padding:10px}div{padding:6px}img{width:100%;margin-top:6px}</style>'
      for (const name of names.slice(i, i + 2))
        for (const prefix of ['../P0/', './']) {
          const src = fs.readFileSync(prefix + folder + name).toString('base64')
          html +=
            '<div>' +
            (prefix === './' ? 'P1 · Vue' : 'P0 · 定稿原型') +
            '　' +
            name +
            '<img src="data:image/png;base64,' +
            src +
            '"></div>'
        }
      await page.setContent(html)
      await page.screenshot({
        path: folder + 'compare-' + (i + 1) + '.png',
        fullPage: true,
      })
    }
  } finally {
    await browser.close()
  }
})()
