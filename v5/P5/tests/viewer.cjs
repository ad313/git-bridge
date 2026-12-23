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
    const launch = performance.now();
    const p = await open("server");
    console.log("workspace first ms", performance.now() - launch);
    p.setDefaultTimeout(60000);
    const click = (name) =>
      p.getByRole("button", { name, exact: true }).click();
    const v = p.locator(".viewer");
    const select = async (id) => {
      await v.locator("label select").selectOption(id);
    };
    const file = async (name) =>
      v.locator(".files button").filter({ hasText: name }).click();
    const wait = async (text) =>
      v.getByText(text, { exact: false }).first().waitFor();
    const ready = async () =>
      v.locator(".feedback").waitFor({ state: "hidden" });
    if (!process.env.P3_RECHECK) {
      await click("develop");
      await p.getByText("D", { exact: true }).first().waitFor();
      await click("范围对比");
      const began = performance.now();
      await select(id1);
      await wait("6 个涉及文件");
      await file("src/price.ts");
      await wait("v4");
      console.log("A-D first ms", performance.now() - began);
      await snapshot(p, "01-summary");
      console.log("T15 summary ok");
      await v.locator("select[aria-label=提交范围]").selectOption({ index: 2 });
      await wait("v3");
      await wait("v2");
      await snapshot(p, "02-commit");
      await v.locator("select[aria-label=提交范围]").selectOption({ index: 0 });
      await wait("v4");
      for (const name of ["导入预览", "导出预览", "导入详情", "导出详情"]) {
        await click(name);
        await wait("6 个涉及文件");
        await wait("4 个净变化");
        await file("src/price.ts");
        await wait("v4");
        await wait("v1");
        console.log(name, "A-D ok");
      }
      await file("empty.txt");
      await wait("空文件");
      await snapshot(p, "03-empty");
      await file("temp.txt");
      await wait("均不存在");
      assert(await v.getByText("下一差异").isDisabled());
      await snapshot(p, "04-reverted");
      await v.locator("select[aria-label=附加分支]").selectOption("edge");
      await v
        .locator(".files button")
        .filter({ hasText: "src/price.ts" })
        .nth(1)
        .waitFor();
      await ready();
      await snapshot(p, "10-branches");
      await click("关闭");
    }
    await click("edge");
    await p.getByText("merge", { exact: true }).first().waitFor();
    await click("范围对比");
    const rangeStart = performance.now();
    await select(id2);
    await v.locator(".files button").filter({ hasText: "long.txt" }).waitFor();
    await ready();
    console.log("edge range first ms", performance.now() - rangeStart);
    if (!process.env.P3_RECHECK) {
      await file("bad.bin");
      await wait("二进制文件");
      await snapshot(p, "05-binary");
      await file("big");
      await wait("超过 4");
      await snapshot(p, "06-limit");
      await file("a&b");
      await wait("<img");
      assert.equal(await v.locator("img").count(), 0);
      await snapshot(p, "07-text");
    }
    const start = performance.now();
    await file("long.txt");
    await wait("unchanged");
    console.log("long switch ms", performance.now() - start);
    await snapshot(p, "08-long");
    await file("bad.bin");
    await file("long.txt");
    await wait("unchanged");
    await ready();
    assert.equal(await v.locator(".meta").count(), 0);
    console.log("rapid switch ok");
    const grip = await v.locator(".grip").boundingBox();
    await p.mouse.move(grip.x + 2, grip.y + 40);
    await p.mouse.down();
    await p.mouse.move(grip.x + 65, grip.y + 40);
    await p.mouse.up();
    assert((await v.locator(".files").boundingBox()).width > 300);
    await click("下一差异");
    await wait("last");
    await ready();
    await click("放大");
    await click("收折文件");
    await snapshot(p, "09-last");
    assert(await v.getByText("下一差异").isDisabled());
    await click("上一差异");
    await wait("old");
    if (process.env.P3_RECHECK) {
      const session = await context.newCDPSession(p);
      for (const [width, height, scale] of [
        [1280, 720, 1],
        [1280, 720, 1.5],
        [1920, 1080, 1],
        [1920, 1080, 1.5],
      ]) {
        await p.setViewportSize({
          width: Math.round(width / scale),
          height: Math.round(height / scale),
        });
        await session.send("Emulation.setDeviceMetricsOverride", {
          width: Math.round(width / scale),
          height: Math.round(height / scale),
          deviceScaleFactor: scale,
          mobile: false,
        });
        await p.waitForTimeout(200);
        assert(await v.getByText("下一差异").isVisible());
        assert(await v.getByText("关闭").isVisible());
        const metrics = await p.evaluate(() => [
          innerWidth,
          innerHeight,
          devicePixelRatio,
        ]);
        assert.deepEqual(metrics, [
          Math.round(width / scale),
          Math.round(height / scale),
          scale,
        ]);
        const png = Buffer.from(
          (
            await session.send("Page.captureScreenshot", {
              format: "png",
              fromSurface: true,
            })
          ).data,
          "base64",
        );
        console.log(
          "viewport",
          metrics,
          png.readUInt32BE(16),
          png.readUInt32BE(20),
        );
        fs.writeFileSync(
          path.join(out, "size-" + width + "-" + scale + ".png"),
          png,
        );
      }
      await session.send("Emulation.clearDeviceMetricsOverride");
      await p.setViewportSize({ width: 1440, height: 900 });
    }
    console.log(
      "scroll",
      await p.evaluate(async () => {
        const el = document.querySelector(".lines"),
          times = [];
        let gaps = 0;
        let start = performance.now(),
          last = start;
        while (performance.now() - start < 10000) {
          await new Promise(requestAnimationFrame);
          const t = performance.now();
          times.push(t - last);
          last = t;
          const rect = el.getBoundingClientRect();
          if (
            !document
              .elementFromPoint(rect.left + 100, rect.top + 50)
              ?.closest(".line")
          )
            gaps++;
          el.scrollTop += 12;
        }
        times.sort((a, b) => a - b);
        return {
          gaps,
          frames: times.length,
          p95: times[Math.floor(times.length * 0.95)],
          over33: times.filter((t) => t > 33.34).length,
        };
      }),
    );
    await click("关闭");
    await p.getByText("merge", { exact: true }).first().waitFor();
    for (const branch of ["load", "files"]) {
      await click(branch);
      await p.locator(".commit-detail").waitFor();
      const start = performance.now();
      await click("范围对比");
      await v.locator(".line").first().waitFor();
      console.log(
        branch,
        "first ms",
        performance.now() - start,
        "rendered files",
        await v.locator(".files button").count(),
      );
      if (branch === "files") {
        await wait("1000 个涉及文件");
        await v
          .locator(".files")
          .evaluate((el) => (el.scrollTop = el.scrollHeight));
        const now = performance.now();
        await file("f0999");
        await ready();
        console.log("1000 last file ms", performance.now() - now);
        await snapshot(p, "12-files");
      } else {
        await wait("10000 次路径变更");
        await snapshot(p, "11-load");
      }
      await click("关闭");
    }
    assert.deepEqual(alerts, []);
    assert.deepEqual(external, []);
    console.log("T17 return ok");
  } finally {
    await browser.close();
  }
})().catch((e) => {
  console.error(e);
  process.exitCode = 1;
});
