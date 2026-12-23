const { chromium } = require('playwright-core')
const assert = require('node:assert/strict')
const fs = require('node:fs')
const path = require('node:path')
const [url, key, id1, id2, work] = process.argv.slice(2)
const out = path.resolve('output/playwright')
const snapshot = async (page, name) => {
  // Suppress the test runner's account directory in the exported image.
  const unmask = await page.evaluateHandle(() => {
    const nodes = [...document.querySelectorAll('.scope-path, .management .wrap, dialog code')]
    const roots = nodes.flatMap((node) => {
      const original = node.textContent
      const masked = original?.replace(/\b[A-Z]:\\Users\\[^\\]+\\AppData\\Local\\Temp\\/gi, '%TEMP%\\')
      if (!original || original === masked) return []
      node.textContent = masked
      return [[node, original]]
    })
    return () => roots.forEach(([node, original]) => { node.textContent = original })
  })
  try { await page.screenshot({ path: path.join(out, name + '.png') }) }
  finally { await unmask.evaluate((restore) => restore()); await unmask.dispose() }
}

;(async () => {
  assert(url.startsWith('http://127.0.0.1:'))
  fs.mkdirSync(out, { recursive: true })
  const browser = await chromium.launch({ channel: 'chrome' })
  const context = await browser.newContext({ viewport: { width: 1440, height: 900 } })
  const alerts = [], external = []
  await context.route('**/*', (route) => {
    if (route.request().url().startsWith(url + '/')) return route.continue()
    external.push(route.request().url())
    return route.abort()
  })
  const open = async (role) => {
    const page = await context.newPage()
    page.on('pageerror', (error) => alerts.push(error.message))
    await page.addInitScript(({key, role}) => {
      window.go = { main: { Bridge: new Proxy({}, {
        get: (_, action) => async (...args) => {
          const response = await fetch('/' + key + '/' + role, {
            method: 'POST', body: JSON.stringify({ Action: action, Args: args }),
          })
          const data = await response.json()
          if (data.error) throw new Error(data.error)
          return data.value
        },
      }) } }
    }, {key, role})
    await page.goto(url)
    if (role === 'pair') await page.getByText('本机完整指纹').waitFor()
    else await page.getByText('提交详情', {exact: true}).waitFor()
    return page
  }
  try {
    const d = await open('server')
    await d.getByRole('button', { name: 'review', exact: true }).click()
    await d.getByText('alpha 分支说明', { exact: true }).waitFor()
    await d.getByText('collision.txt', {exact:true}).waitFor()
    await snapshot(d, '01-server-workspace')
    await d.getByRole('button', { name: '项目设置' }).click()
    await d.getByText(id1, {exact:true}).waitFor()
    await snapshot(d, '02-project-rules')
    await d.getByRole('button', {name:'关闭',exact:true}).click()
    let releaseLate, markLate
    const lateStarted = new Promise((resolve) => { markLate = resolve })
    const lateRelease = new Promise((resolve) => { releaseLate = resolve })
    let held = false
    await d.route(url + '/' + key + '/server', async (route) => {
      const call = route.request().postDataJSON()
      if (!held && call.Action === 'Detail' && call.Args[1] === id1) {
        held = true
        markLate()
        await lateRelease
      }
      await route.continue()
    })
    await d.getByRole('button', { name: /alpha 根提交/ }).click()
    await lateStarted
    await d.getByRole('button', { name: 'beta', exact: true }).click()
    await d.locator('.history').getByText('beta 根提交', {exact: true}).waitFor()
    releaseLate()
    await d.getByText('提交详情',{exact:true}).waitFor()
    assert.equal(await d.getByText('alpha 分支说明', {exact:true}).count(),0)
    await d.getByRole('button', { name: '项目设置' }).click()
    await d.getByText(id2,{exact:true}).waitFor()
    await d.getByRole('button', {name:'关闭',exact:true}).click()
    await d.getByRole('button', { name: 'alpha', exact: true }).click()
    const search=d.getByRole('searchbox',{name:'搜索提交'})
    await search.fill('测试作者')
    await d.getByText('alpha 根提交',{exact:true}).waitFor()
    const oid=await d.locator('.commit-detail code').innerText()
    assert.match(oid,/^[a-f0-9]{40}$/)
    await search.fill(oid)
    await d.getByText('alpha 根提交',{exact:true}).waitFor()
    await d.getByText('首页.txt',{exact:true}).waitFor()
    await snapshot(d,'03-search-full-id')
    await search.fill('definitely-no-result')
    await d.getByText('没有匹配的提交。').waitFor()
    assert.equal(await d.getByText('提交详情',{exact:true}).count(),0)
    for(const tab of ['交接包','操作记录','设备与存储','工作区']){
      await d.locator('nav').getByRole('button',{name:tab}).click()
      await d.locator('#work h2').waitFor()
    }
    const l = await open('client')
    await l.locator('nav').getByRole('button',{name:'设备与存储'}).click()
    await l.getByText('对端完整指纹').waitFor()
    const fingerprints = await l.locator('.fingerprints code').allTextContents()
    assert.equal(fingerprints.length,2)
    fingerprints.forEach((value)=>assert.match(value,/^[A-F0-9]{64}$/))
    await snapshot(l,'04-client-pairing')
    await l.locator('nav').getByRole('button',{name:'操作记录'}).click()
    await l.getByText('绑定客户端工作目录',{exact:true}).first().waitFor()
    await snapshot(l,'05-real-activity')
    await l.getByRole('button',{name:'develop',exact:true}).click()
    await l.getByRole('button',{name:'切换到此分支'}).click()
    await l.getByText('目标分支　develop').waitFor()
    await snapshot(l,'06-checkout-confirmation')
    await l.getByRole('button',{name:'确认切换',exact:true}).click()
    await l.getByText('已检出 develop',{exact:true}).waitFor()
    await l.getByRole('button',{name:'review',exact:true}).click()
    await l.getByRole('button',{name:'切换到此分支'}).click()
    await l.getByText('目标分支　review').waitFor()
    const collision = path.join(work,'collision.txt')
    fs.writeFileSync(collision,'ignored fixture bytes\n',{ flag:'wx' })
    try {
      await l.getByRole('button',{name:'确认切换',exact:true}).click()
      await l.getByRole('alert').getByText(/碰撞/).waitFor()
      assert.equal(fs.readFileSync(collision,'utf8'),'ignored fixture bytes\n')
      await snapshot(l,'07-checkout-collision')
    } finally { fs.unlinkSync(collision) }
    const pair = await open('pair')
    await pair.getByRole('button',{name:'导入邀请或项目授权'}).click()
    await pair.getByRole('button',{name:'选择 .gbpair 文件'}).click()
    const fingerprint = await pair.locator('[data-fingerprint]').innerText()
    await pair.getByRole('textbox',{name:'从可信渠道获取并输入对端完整指纹'}).fill('0'.repeat(64))
    await pair.getByRole('button',{name:'确认导入'}).click()
    await pair.getByRole('alert').filter({hasText:'完整公钥指纹'}).waitFor()
    await snapshot(pair,'08-pairing-fingerprint-rejected')
    await pair.getByRole('textbox',{name:'从可信渠道获取并输入对端完整指纹'}).fill(fingerprint)
    await pair.getByRole('button',{name:'确认导入'}).click()
    await pair.getByText('●　设备已配对',{exact:true}).waitFor()
    assert.deepEqual(alerts,[])
    assert.deepEqual(external,[])
    console.log('PASS Chrome '+browser.version()+' / actual Go-CNG-SQLite-Git fixture / four tabs / two projects / delayed detail / search and empty detail / checkout and ignored collision / invalid then valid fingerprint / 8 screenshots / no external requests')
  } finally {
    await context.close()
    await browser.close()
  }
})().catch((error) => { console.error(error); process.exitCode=1 })

