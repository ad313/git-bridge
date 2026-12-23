const { chromium } = require('playwright-core')
const fs = require('node:fs'),
  assert = require('node:assert/strict'),
  path = require('node:path')
const root = path.resolve(__dirname, '..')
process.chdir(root)
const out = 'output/playwright'
fs.mkdirSync(out, { recursive: true })
const log = []
function pass(s) {
  log.push('PASS ' + s)
  console.log(log.at(-1))
}
async function verify(browser, width, height, scale, full = false) {
  const context = await browser.newContext({
    viewport: {
      width: Math.round(width / scale),
      height: Math.round(height / scale),
    },
    deviceScaleFactor: scale,
  })
  const page = await context.newPage(),
    errors = []
  page.setDefaultTimeout(6000)
  page.on('pageerror', (e) => errors.push(String(e)))
  page.on('console', (m) => {
    if (m.type() === 'error') errors.push(m.text())
  })
  let clicks = 0,
    inject = false
  await page.addInitScript(() => {
    window.calls = 0
    window.go = {
      main: {
        Bridge: {
          Run: (id, op) =>
            new Promise((resolve, reject) => {
              if (op === 'confirm') window.calls++
              const delay = window.delay || 40
              window.delay = 0
              setTimeout(
                () => (window.fail ? reject('模拟失败') : resolve()),
                delay,
              )
            }),
          Cancel: async () => {},
        },
      },
    }
  })
  await page.route('**/*', (r) => {
    const u = new URL(r.request().url())
    if (u.origin !== 'http://localhost') return r.abort()
    const file = u.pathname === '/' ? 'index.html' : u.pathname.slice(1)
    if (!/^(index\.html|assets\/[\w.-]+)$/.test(file)) return r.abort()
    if (inject && file.startsWith('assets/demo-')) {
      const attack = '<img src=x onerror=window.injected=1>'
      const body = fs
        .readFileSync(path.join(root, 'dist', file), 'utf8')
        .replace('修复重复退款导致的订单状态异常', attack)
        .replace('Service.ts', attack + 'Service.ts')
        .replace('return value.trim();', attack)
      return r.fulfill({ body, contentType: 'text/javascript' })
    }
    return r.fulfill({ path: path.join(root, 'dist', file) })
  })
  const l = (s) => page.locator(s),
    btn = (name, scope = 'body') =>
      l(scope).getByRole('button', { name, exact: true }).first()
  const tap = async (name, scope) => btn(name, scope).click()
  const shot = async (name, force = false) => {
    if (!full && !force) return
    await page.mouse.move(1, 1)
    await page.screenshot({ path: out + '/' + name + '.png' })
  }
  const check = async () => {
    const issue = await page.evaluate(() => {
      const box =
        document.querySelector('#diff[open]') ||
        document.querySelector('#modal[open]') ||
        document.documentElement
      return [
        box,
        ...box.querySelectorAll(
          'header,footer,main,.actions,.tools,.diffTitle,.inspect,#paths,.ends,.bar',
        ),
      ]
        .filter((e) => e.clientWidth && e.scrollWidth > e.clientWidth + 3)
        .map((e) => [
          e.tagName,
          e.id,
          e.className,
          e.clientWidth,
          e.scrollWidth,
        ])
    })
    assert.deepEqual(issue, [])
  }
  const tag = width + 'x' + height + '-' + scale * 100
  try {
    await page.goto('http://localhost')
    await l('.workFile').first().waitFor()
    await check()
    await shot('01-workspace')
    await shot(tag + '-work', true)
    for (const [label, id] of [
      ['交接包', '02-package'],
      ['操作记录', '03-log'],
      ['设备与存储', '04-device'],
    ]) {
      await tap(label, 'nav')
      await check()
      await shot(id)
    }
    await tap('工作区', 'nav')
    if (full) {
      for (const name of [
        '调整项目和分支高度',
        '调整提交详情高度',
        '调整提交详情和变更文件宽度',
      ]) {
        const bar = page.getByRole('separator', { name })
        await bar.press(name.includes('高度') ? 'ArrowUp' : 'ArrowRight')
        await bar.dblclick()
      }
      await l('.workFile').first().click()
      await tap('↓ 下一个差异')
      await tap('↑ 上一个差异')
      await tap('返回工作区')
    }
    await tap('导入交接包')
    await l('.conflictSides').waitFor()
    await shot('05-import')
    await check()
    await tap('1　直接快进', '#modal')
    assert(await l('.summaryButton.selected').count())
    await tap('取消', '#modal')
    await tap('导出交接包')
    await shot('06-export')
    await check()
    await tap('取消', '#modal')
    await tap('客户端 ⇄')
    await shot('07-server')
    await tap('导入交接包')
    await shot('08-review')
    await tap('取消', '#modal')
    const view = async (outgoing, hist) => {
      await l('#paths button.path').first().waitFor()
      assert.equal(await l('.summaryButton.selected').count(), 1)
      await l('.inspect>div:first-child button').nth(1).click()
      await l('#paths button.path').first().click()
      assert.match(await l('#diff .sides').innerText(), /修改前/)
      await page.keyboard.press('Escape')
      await l('#diff').waitFor({ state: 'detached' })
      assert.equal(await l('.inspect .selected').count(), 1)
      assert(
        await page.evaluate(() =>
          document.activeElement.matches('button.path'),
        ),
      )
      await l('.summaryButton').click()
      const origin = l('#paths button.path').first()
      await origin.click()
      await l('#diff[open]').waitFor()
      await check()
      assert.match(await l('#diff .sides').innerText(), /交接前/)
      if (outgoing && !hist) {
        await shot('09-diff')
        await shot(tag + '-diff', true)
      }
      if (full) {
        await l('#diff .grip').press('ArrowRight')
        await l('#diff .grip').dblclick()
      }
      await tap('下一个文件', '#diff')
      await tap('上一个文件', '#diff')
      await tap('收起文件栏')
      await tap('展开文件栏')
      await tap('最大化', '#diff')
      await tap('还原', '#diff')
      await tap('关闭对比')
      assert(await origin.evaluate((e) => document.activeElement === e))
      if (hist) {
        await shot(outgoing ? '10-history' : '11-in-history')
        await tap('关闭', '#modal')
      }
    }
    for (const outgoing of [true, false]) {
      await tap(outgoing ? '导出交接包' : '导入交接包')
      if (!outgoing) await tap('1　直接快进', '#modal')
      if (full && outgoing) {
        await l('[name=pick]').first().uncheck()
        assert(await btn('生成交接包').isDisabled())
        await l('[name=pick]').first().check()
        await l('[name=pick]').nth(2).check()
        assert.match(await l('#paths').innerText(), /feature\/refund/)
        await l('[name=pick]').nth(2).uncheck()
        await l('.previewGrip').press('ArrowRight')
        await l('.previewGrip').dblclick()
      }
      await view(outgoing, false)
      await tap('最大化', '#modal')
      await tap('还原', '#modal')
      if (!outgoing) await shot(tag + '-preview', true)
      await tap(outgoing ? '生成交接包' : '仅导入回交包', '#modal')
      const ok = btn('确认', 'dialog dialog')
      await ok.evaluate((el) => {
        el.click()
        el.click()
      })
      await l('#modal').waitFor({ state: 'detached' })
      assert.equal(await page.evaluate(() => window.calls), ++clicks)
      await tap(outgoing ? '导出历史' : '导入历史')
      await tap('查看详情')
      await view(outgoing, true)
      await tap('工作区', 'nav')
    }
    const sidebar = l('#side'),
      sep = l('section>.splitter')
    const w = async () => Math.round((await sidebar.boundingBox()).width)
    const initial = await w()
    await sep.press('ArrowLeft')
    assert((await w()) < initial)
    await sep.dblclick()
    assert.equal(await w(), initial)
    const box = await sep.boundingBox()
    await page.mouse.move(box.x + 3, box.y + 50)
    await page.mouse.down()
    await page.mouse.move(box.x - 24, box.y + 50, { steps: 5 })
    await page.mouse.up()
    const dragged = await w()
    assert(dragged < initial)
    await tap('切换侧栏')
    assert(!(await sidebar.isVisible()))
    await tap('切换侧栏')
    await tap('操作记录', 'nav')
    await l('.logTools button').last().click()
    assert.equal(await l('.importRow').count(), 2)
    await page.reload()
    await sidebar.waitFor()
    assert.equal(await w(), dragged)
    await tap('恢复默认布局')
    assert.equal(await w(), initial)
    if (full) {
      await page.evaluate(() => (window.delay = 450))
      await tap('web-console')
      await tap('shared-sdk')
      await page.waitForTimeout(550)
      assert.equal(await l('h2').innerText(), 'shared-sdk')
      await page.evaluate(() => (window.delay = 450))
      await tap('web-console')
      await tap('取消', 'footer')
      await page.waitForTimeout(550)
      assert.equal(await l('h2').innerText(), 'shared-sdk')
      await page.evaluate(() => (window.fail = true))
      await tap('web-console')
      await l('footer')
        .getByText(/请求失败/)
        .waitFor()
      await page.evaluate(() => (window.fail = false))
      await l('input[type=search]').fill('<img src=x onerror=alert(1)>')
      await l('#info')
        .getByText(/没有匹配/)
        .waitFor()
      assert.equal(await l('img').count(), 0)
      assert.equal(await page.evaluate(() => window.open('about:blank')), null)
      inject = true
      await page.reload()
      await l('.workFile').first().waitFor()
      assert.match(await l('#info').innerText(), /<img src=x/)
      await l('.workFile').first().click()
      assert.match(await l('#lines').innerText(), /<img src=x/)
      assert.match(await l('#diff h3').innerText(), /<img src=x/)
      assert.equal(await l('img').count(), 0)
      assert.equal(await page.evaluate(() => window.injected), undefined)
      pass(
        'untrusted commit, path and code as text / navigation guard / six splitters / multi-branch',
      )
      await page.evaluate(() =>
        localStorage.setItem('GitBridge.P1.layout.v1', 'bad'),
      )
      await page.reload()
      await l('footer')
        .getByText(/布局记录损坏/)
        .waitFor()
    }
    assert.deepEqual(errors, [])
    pass(
      tag +
        ' navigation / conflict / 4 entries / focus / duplicate / resize / reload' +
        (full ? ' / race / cancel / error / corrupt state' : ''),
    )
  } catch (e) {
    console.error(errors)
    await page.screenshot({ path: out + '/failure.png' })
    throw e
  } finally {
    await context.close()
  }
}
;(async () => {
  const browser = await chromium.launch({ channel: 'chrome' })
  try {
    for (const args of [
      [1440, 900, 1, true],
      [1280, 720, 1.5],
      [1280, 720, 1],
      [1920, 1080, 1],
      [1920, 1080, 1.5],
    ])
      await verify(browser, ...args)
    fs.writeFileSync(
      'browser-results.txt',
      browser.version() + '\n' + log.join('\n') + '\n',
    )
  } finally {
    await browser.close()
  }
})()
