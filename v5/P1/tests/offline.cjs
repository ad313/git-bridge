const {chromium}=require('playwright-core')
const {build}=require('vite')
const path=require('node:path'),fs=require('node:fs'),os=require('node:os'),assert=require('node:assert/strict')
process.chdir(path.resolve(__dirname,'..'))
const dir=fs.mkdtempSync(path.join(os.tmpdir(),'gb-offline-'))
;(async()=>{
 let browser
 try{
 await build({mode:'production',logLevel:'error',build:{outDir:dir}})
 const exe=fs.readFileSync('release/GitBridge-P1-production.exe')
 const files=['index.html',...fs.readdirSync(path.join(dir,'assets')).map(x=>'assets/'+x)]
 for(const f of files){
 const data=fs.readFileSync(path.join(dir,f))
 assert(exe.includes(data),f+' differs from embedded version')
 assert.doesNotMatch(data.toString(),/order-service|演示场景|重置演示数据|修复重复退款/)
 }
 browser=await chromium.launch({channel:'chrome'})
 const ctx=await browser.newContext({offline:true})
 const page=await ctx.newPage(),external=[]
 page.setDefaultTimeout(6000)
 await page.route('**/*',req=>{
 const u=new URL(req.request().url())
 const file=u.pathname==='/'?'index.html':u.pathname.slice(1)
 if(u.origin!=='http://localhost'||!files.includes(file)){external.push(u.href);return req.abort()}
 return req.fulfill({path:path.join(dir,file)})
 })
 await page.goto('http://localhost')
 await page.locator('nav').waitFor()
 assert.match(await page.locator('body').innerText(),/暂无项目/)
 assert.equal(await page.locator('#resetDemo').count(),0)
 assert.doesNotMatch(await page.locator('header').innerText(),/⇄/)
 for(const label of ['交接包','操作记录','设备与存储','工作区']){
 await page.locator('nav').getByText(label).click()
 assert.equal(await page.locator('h2').innerText(),label)
 }
 assert.deepEqual(external,[])
 await page.screenshot({path:'output/playwright/production-offline.png'})
 console.log('PASS production embedded bytes '+files.join(', ')+' / offline 4 pages / zero external requests / no demo controls')
 }finally{if(browser)await browser.close();fs.rmSync(dir,{recursive:true,force:true,maxRetries:4});assert(!fs.existsSync(dir))}
})()
