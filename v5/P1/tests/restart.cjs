const { chromium } = require('playwright-core')
const fs = require('node:fs'),
  os = require('node:os'),
  path = require('node:path'),
  assert = require('node:assert/strict')
process.chdir(path.resolve(__dirname, '..'))
const profile = fs.mkdtempSync(path.join(os.tmpdir(), 'gb-layout-'))
async function visit(restart) {
  const ctx = await chromium.launchPersistentContext(profile, {
    channel: 'chrome',
    viewport: { width: 1440, height: 900 },
  })
  try {
    const p = ctx.pages()[0]
    p.setDefaultTimeout(6000)
    await p.route('**/*', (r) => {
      const u = new URL(r.request().url())
      if (u.origin !== 'http://localhost') return r.abort()
      const file = u.pathname === '/' ? 'index.html' : u.pathname.slice(1)
      if (!/^(index\.html|assets\/[\w.-]+)$/.test(file)) return r.abort()
      return r.fulfill({ path: path.resolve('dist', file) })
    })
    await p.goto('http://localhost')
    const side = p.locator('#side')
    await side.waitFor()
    const btn = (s) => p.getByRole('button', { name: s, exact: true }).first()
    if (!restart) {
      await p.locator('section>.splitter').press('ArrowLeft')
      await btn('导出交接包').click()
      await btn('最大化').click()
      await p.locator('#paths button.path').first().click()
      await btn('收起文件栏').click()
      await p.waitForTimeout(300)
    } else {
      assert.equal((await side.boundingBox()).width, 222)
      await btn('导出交接包').click()
      await p.locator('.compare.maximized').waitFor()
      await p.locator('#paths button.path').first().click()
      await p.locator('#diff.fold').waitFor()
      await p.locator('#diff').getByText('恢复默认布局').click()
      await btn('返回预览').click()
      await p.locator('#modal').getByText('恢复默认布局').click()
      await btn('取消').click()
      await btn('恢复默认布局').click()
      assert.equal((await side.boundingBox()).width, 238)
      console.log(
        'PASS Chrome process restart: sidebar 222px, preview maximized, diff folded; reset 238px',
      )
    }
  } finally {
    await ctx.close()
  }
}
;(async () => {
  try {
    await visit(false)
    await visit(true)
  } finally {
    fs.rmSync(profile, { recursive: true, force: true, maxRetries: 5 })
    assert(!fs.existsSync(profile))
  }
})()
