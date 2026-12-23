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
    else
      await page
        .getByRole("button", { name: "交接包", exact: true })
        .first()
        .waitFor();
    return page;
  };
  try {
    const p = await open("client");
    p.setDefaultTimeout(120000);
    const btn = (name) => p.getByRole("button", { name, exact: true }).first();
    const click = (name) => btn(name).click();
    const snap = async (name) => {
      await p.waitForTimeout(300);
      await snapshot(p, name);
    };
    await click("交接包");
    await click("选择交接包");
    await btn("仅导入快照").waitFor();
    if (work === "P5First") {
      await snap("00-first-preview");
      await click("导入并检出");
      await btn("确认检出").waitFor();
      await snap("00-first-checkout");
      await click("确认检出");
      await p.getByText(/工作区已更新/).waitFor();
      assert.deepEqual(alerts, []);
      console.log("PASS first checkout");
      return;
    }
    await snap("01-preview");
    await click("全部文件与提交对比");
    const files = p.locator("dialog .files code");
    await files.first().waitFor();
    assert.equal(await files.count(), 3);
    await snap("02-summary");
    await p.getByLabel("提交范围").selectOption({ index: 2 });
    await files.nth(1).waitFor({ state: "detached" });
    await files.first().waitFor();
    await snap("03-single");
    await p.getByLabel("提交范围").selectOption("");
    await files.nth(2).waitFor();
    await click("关闭");
    await click("仅导入快照");
    await btn("检查更新").waitFor();
    await snap("04-saved");
    await click("检查更新");
    await btn("确认快进").waitFor();
    await snap("05-confirm");
    await click("取消更新");
    await p.getByText(/已取消更新/).waitFor();
    await snap("06-cancel");
    await click("检查更新");
    await click("确认快进");
    await p.getByText(/工作区已更新/).waitFor();
    await click("导入历史");
    await p.locator(".receive strong").first().waitFor();
    await snap("07-history");
    assert.deepEqual(alerts, []);
    assert.deepEqual(external, []);
    console.log(
      "PASS preview / summary 3 paths / single / snapshot / cancel / retry / fast-forward / history",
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
