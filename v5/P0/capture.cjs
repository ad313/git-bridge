const {chromium}=require('playwright-core');
(async()=>{
 const browser=await chromium.launch({channel:'chrome'});
 try{
 const page=await browser.newPage({viewport:{width:1440,height:900}});
 await page.route('**/*',r=>r.request().url()==='http://localhost/'?r.fulfill({path:'../GitBridge.html',contentType:'text/html; charset=utf-8'}):r.abort());
 await page.goto('http://localhost/');
 const snap=async name=>{console.log(name,(await page.locator('dialog[open]').count()?await page.locator('dialog[open]').last().innerText():await page.locator('body').innerText()).slice(0,350));await page.screenshot({path:'output/playwright/'+name+'.png'})};
 const click=async name=>page.getByText(name,{exact:true}).first().click({timeout:2000});
 await snap('01-workspace');
 for(const [label,id] of [['交接包','02-package'],['操作记录','03-log'],['设备与存储','04-device'],['导入交接包','05-import'],['导出交接包','06-export'],['客户端 ⇄','07-server']]){
   await page.reload(); await click(label); await snap(id)
 }
 await click('导入交接包'); await snap('08-review');
 await page.reload(); await click('导出交接包'); await page.locator('button.path:visible').first().click({timeout:2000}); await snap('09-diff');
 await page.reload(); await click('导出交接包'); await click('生成交接包'); await page.keyboard.press('Escape'); await click('查看详情'); await snap('10-history');
 }finally{await browser.close()}
})()