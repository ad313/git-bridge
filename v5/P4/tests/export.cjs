const { chromium } = require("playwright-core");
const assert = require("node:assert/strict");
const fs = require("node:fs");
const path = require("node:path");
const [url, key, id1, id2, work] = process.argv.slice(2);
const out = path.resolve("output/playwright");
const snapshot = async (page, name) => {
  // Suppress the test runner's account directory in the exported image.
  const unmask = await page.evaluateHandle(() => {
    const nodes = [
      ...document.querySelectorAll(
        ".scope-path, .management .wrap, dialog code",
      ),
    ];
    const roots = nodes.flatMap((node) => {
      const original = node.textContent;
      const masked = original?.replace(
        /\b[A-Z]:\\Users\\[^\\]+\\AppData\\Local\\Temp\\/gi,
        "%TEMP%\\",
      );
      if (!original || original === masked) return [];
      node.textContent = masked;
      return [[node, original]];
    });
    return () =>
      roots.forEach(([node, original]) => {
        node.textContent = original;
      });
  });
  try {
    await page.screenshot({ path: path.join(out, name + ".png") });
  } finally {
    await unmask.evaluate((restore) => restore());
    await unmask.dispose();
  }
};

(async () => {
  assert(url.startsWith("http://127.0.0.1:"));
  fs.mkdirSync(out, { recursive: true });
  const browser = await chromium.launch({ channel: "chrome" });
  const context = await browser.newContext({
    viewport: { width: 1440, height: 900 },
  });
  const alerts = [],
    external = [];
  await context.route("**/*", (route) => {
    if (
      route
        .request()
        .url()
        .startsWith(url + "/")
    )
      return route.continue();
    external.push(route.request().url());
    return route.abort();
  });
  const open = async (role) => {
    const page = await context.newPage();
    page.on("pageerror", (error) => alerts.push(error.message));
    await page.addInitScript(
      ({ key, role }) => {
        const active = new Map();
        window.go = {
          main: {
            Bridge: new Proxy(
              {},
              {
                get:
                  (_, action) =>
                  async (...args) => {
                    if (action === "CancelRead") {
                      active.get(args[0])?.abort();
                      return;
                    }
                    const controller = new AbortController();
                    active.set(args[0], controller);
                    try {
                      const response = await fetch("/" + key + "/" + role, {
                        signal: controller.signal,
                        method: "POST",
                        body: JSON.stringify({ Action: action, Args: args }),
                      });
                      const data = await response.json();
                      if (data.error) throw new Error(data.error);
                      return data.value;
                    } finally {
                      active.delete(args[0]);
                    }
                  },
              },
            ),
          },
        };
      },
      { key, role },
    );
    await page.goto(url);
    if (role === "pair") await page.getByText("本机完整指纹").waitFor();
    else await page.getByText("提交详情", { exact: true }).waitFor();
    return page;
  };
  try {
    const p = await open("server");
    p.setDefaultTimeout(60000);
    const btn = (name) => p.getByRole("button", { name, exact: true }).first();
    const click = (name) => btn(name).click();
    const snap = async (name) => {
      await p.waitForTimeout(300);
      await snapshot(p, name);
    };
    await click("交接包");
    const gen = btn("生成交接包");
    await gen.waitFor();
    await snap("01-full");
    await p.getByLabel("edge", { exact: true }).check();
    await p.locator(".range").nth(1).waitFor();
    await p.locator("input[type=number]").fill("1");
    await p.getByText("确认超预算").waitFor();
    assert(await gen.isDisabled());
    await p.getByLabel("确认全量").check();
    assert(await gen.isDisabled());
    await snap("02-shared");
    await p.getByLabel("确认超预算").check();
    assert(await gen.isEnabled());
    await p.getByLabel("edge", { exact: true }).uncheck();
    await p.locator(".range").nth(1).waitFor({ state: "detached" });
    await p.getByText("确认全量").waitFor();
    assert(await gen.isDisabled());
    await click("取消");
    await p.getByText("尚未生成交接包").waitFor();
    await click("待处理");
    await click("读取控制包");
    await p.getByText("增量补差").waitFor();
    await snap("03-delta");
    await click("查看差异");
    await p.getByLabel("提交范围").waitFor();
    await p
      .locator("dialog")
      .getByText("src/price.ts", { exact: true })
      .last()
      .click();
    await p.locator("dialog").getByText(/v4/).first().waitFor();
    await snap("03-summary");
    await p.getByLabel("提交范围").selectOption(id2);
    await p.locator("dialog").getByText(/v3/).first().waitFor();
    await snap("04-commit");
    await p.getByLabel("提交范围").selectOption("");
    await p.locator("dialog").getByText(/v4/).first().waitFor();
    await click("关闭");
    await click("取消");
    await p.getByText("尚未生成交接包").waitFor();
    await click("待处理");
    await p.getByText("增量补差").waitFor();
    await p.getByLabel("确认超预算").check();
    await snap("04-confirm");
    const batch = (await p.locator(".actions span").innerText()).split(" ")[1];
    const length = (await p.locator(".metrics h3").last().innerText()).trim();
    const files = await p.locator(".columns p").allInnerTexts();
    assert.equal(files.length, 6);
    await gen.click();
    await btn("重取原件").waitFor();
    assert(
      (await p.locator(".range .scope-path").innerText()).includes(
        batch + ".gbx",
      ),
    );
    assert((await p.locator(".range h3").innerText()).includes(length));
    console.log("PASS preview = outbox", batch, length);
    await snap("05-outbox");
    await click("标记已转交");
    await p.getByText("已转交", { exact: true }).waitFor();
    await click("重取原件");
    await p.getByText(/已核验并重取/).waitFor();
    await p.locator("summary").first().click();
    const recorded = await p.locator("details p").allInnerTexts();
    assert.equal(recorded.length, files.length);
    for (const row of recorded) {
      const [path, count] = row.split(" · ");
      assert(files.some((v) => v.includes(path) && v.includes(count)));
    }
    console.log("PASS all path counts", recorded);
    await snap("06-transfer");
    await click("导出历史");
    await p
      .locator("summary")
      .first()
      .evaluate((e) => (e.parentElement.open = true));
    await click("查看固定范围");
    await p.getByLabel("提交范围").waitFor();
    await p
      .locator("dialog .files code")
      .filter({ hasText: "src/price.ts" })
      .click();
    await p.locator("dialog").getByText(/v4/).first().waitFor();
    await snap("07-history");
    await click("关闭");
    assert.deepEqual(alerts, []);
    assert.deepEqual(external, []);
    console.log(
      "PASS UI branches, confirmations, range, cancellation, publication, transfer and retrieval",
    );
  } catch (e) {
    for (const page of context.pages()) {
      console.log((await page.locator("body").innerText()).slice(-1100));
      await snapshot(page, "failure");
    }
    throw e;
  } finally {
    await browser.close();
  }
})().catch((e) => {
  console.error(e);
  process.exitCode = 1;
});
