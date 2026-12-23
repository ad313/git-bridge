<script setup lang="ts">
import { ref, onMounted, onBeforeUnmount, computed } from "vue";
import { host, errorText, type Batch, type Project, type Scope } from "./api";
import Receive from "./Receive.vue";
import Viewer from "./Viewer.vue";
const p = defineProps<{
  project?: Project;
  branch: string;
  server: boolean;
  checked?: string;
}>();
defineEmits<{ updated: []; back: [] }>();
const tab = ref(0),
  chosen = ref(p.server && p.branch ? [p.branch] : []),
  draft = ref<Batch>(),
  sent = ref<Batch[]>([]),
  busy = ref(false),
  note = ref(""),
  full = ref(false),
  over = ref(false),
  budget = ref(10485760),
  view = ref<{ s: Scope; b: string }>(),
  focus = ref(-1);
const id = p.project?.Card.Id || "",
  tooBig = computed(() => !!draft.value && draft.value.Size > budget.value);
async function run(fn: () => Promise<void>) {
  if (busy.value) return;
  busy.value = true;
  note.value = "";
  try {
    await fn();
  } catch (e) {
    note.value = errorText(e);
  } finally {
    busy.value = false;
  }
}
async function trial() {
  draft.value = undefined;
  full.value = over.value = false;
  focus.value = -1;
  draft.value = await host().Preview(id, chosen.value.slice());
}
async function history() {
  sent.value = (await host().Outbox()).reverse();
}
function select(i: number) {
  run(async () => {
    tab.value = i;
    draft.value = undefined;
    await host().CancelExport();
    if (i === 0) await trial();
    else await history();
  });
}
onMounted(() => select(p.server?0:4));
onBeforeUnmount(() => {
  void host().CancelExport();
});
function publish() {
  run(async () => {
    let b = draft.value!;
    draft.value = undefined;
    let out = await host().Publish(
      b.Digest,
      budget.value,
      full.value,
      over.value,
    );
    await history();
    tab.value = 1;
    note.value = "已生成 · " + out.Size + " B";
  });
}
function retrieve(b: Batch, mark: boolean) {
  run(async () => {
    const path = await host().Retrieve(b.Manifest.Package, mark);
    await history();
    note.value = mark ? "已标记转交，等待独立回执" : "已核验并重取至 " + path;
  });
}
function control(send: boolean) {
  run(async () => {
    if (send) {
      await host().Advertise(id, p.branch);
      chosen.value = [];
    } else {
      let f = await host().Choose("control");
      if (!f.Token) return;
      await host().Control(f.Token);
    }
    await trial();
    note.value = send
      ? "已排队版本目录，请生成控制包"
      : "已核验控制包并重新试算";
  });
}
const replies: Record<string, string> = {
  received: "对端已确认",
  missing: "对端缺少基础",
};
const short = (v: string) => (v === "empty" ? "空树" : v.slice(0, 10));
</script>
<template>
  <article class="exchange">
    <div class="bar">
      <h2>交接包</h2>
      <span
        >{{ server || tab===4 || tab===2 ? "服务端 → 客户端" : "客户端 → 服务端" }}　/　{{
          project?.Name
        }}</span
      ><button class="push" @click="$emit('back')">返回工作区</button>
    </div>
    <div class="bar tabs">
 <button v-if="!server" :class="{active:tab===4}" @click="select(4)">接收与更新</button>
      <button
        v-for="(name, i) in ['待处理', '发件箱', '导入历史', '导出历史']"
        :class="{ active: tab === i }"
        :disabled="busy"
        @click="select(i)"
      >
        {{ name }}
      </button>
    </div>
    <p v-if="note" role="status" class="scope-path">{{ note }}</p>
    <p v-if="busy">正在核验范围与交接包…</p>
    <Receive v-if="!server && (tab===4 || tab===2)" :key="tab" :history="tab===2" @updated="$emit('updated')" />
 <template v-else-if="tab === 0">
      <div class="bar tools">
        <b>导出预览</b
        ><label v-if="server" v-for="br in project?.Card.Rule.Branches"
          ><input
            type="checkbox"
            :disabled="busy"
            v-model="chosen"
            :value="br"
            @change="run(trial)"
          />{{ br }}</label
        >
        <button class="push" :disabled="busy || !branch" @click="control(true)">
          固定并发送版本目录</button
        ><button :disabled="busy" @click="control(false)">读取控制包</button
        ><button :disabled="busy" @click="run(trial)">重新试算</button>
      </div>
      <small v-if="branch"
        >版本目录会在绑定库中保留
        {{ branch }} 的当前提交，供对端核对共同基础。</small
      >
      <p v-if="!server">
        当前检出 {{ checked || "无" }} · 浏览 {{ branch }} ·
        本阶段仅发送控制消息
      </p>
      <template v-if="draft?.Size">
        <div class="metrics">
          <div>
            <small>传输方式</small>
            <h3>
              {{
                draft.Full
                  ? "全量快照"
                  : draft.Ranges
                    ? "增量补差"
                    : "纯控制消息 · 零代码"
              }}
            </h3>
          </div>
          <div>
            <small>最大项目 · 载荷估算</small>
            <h3>{{ draft.Name }} {{ draft.Estimate }} B</h3>
          </div>
          <div>
            <small>成品 · {{ draft.Objects?.length || 0 }} 个对象</small>
            <h3>{{ draft.Size }} B</h3>
          </div>
          <label
            >预算（B）
            <input
              type="number"
              min="0"
              step="1"
              v-model.number="budget"
              @input="over = false"
          /></label>
        </div>
        <p v-for="m in draft.Manifest.Messages">
          {{ m.Kind }} · {{ m.Branch }}
        </p>
        <div class="warn" v-if="draft.Full || tooBig">
          <span v-if="draft.Full">{{
            draft.Reasons?.join("，") || "无可复用前置对象"
          }}</span
          ><label v-if="draft.Full"
            ><input type="checkbox" v-model="full" />确认全量</label
          ><label v-if="tooBig"
            ><input type="checkbox" v-model="over" />确认超预算</label
          >
        </div>
        <div class="bar actions">
          <span>批次 {{ draft.Manifest.Package }}</span
          ><button class="push" :disabled="busy" @click="select(1)">取消</button
          ><button
            class="primary"
            :disabled="
              busy ||
              !Number.isSafeInteger(budget) ||
              budget < 0 ||
              (draft.Full && !full) ||
              (tooBig && !over)
            "
            @click="publish"
          >
            生成交接包
          </button>
        </div>
        <div v-for="(s, i) in draft.Ranges" class="range">
          <div class="bar">
            <h3>
              {{ draft.Manifest.Items[0].Heads[i].Branch }} →
              {{ draft.Manifest.Items[0].Heads[i].Branch }}
            </h3>
            <code :title="s.Base + ' → ' + s.Tip"
              >{{ short(s.Base) }} → {{ short(s.Tip) }}</code
            ><span
              >{{ s.Commits.length }} 次提交 · {{ s.Files.length }} 个文件</span
            ><button
              class="push"
              @click="view = { s, b: draft.Manifest.Items[0].Heads[i].Branch }"
            >
              查看差异
            </button>
          </div>
          <div class="columns">
            <div>
              <button :class="{ active: focus === -1 }" @click="focus = -1">
                全部变更文件
              </button>
              <button
                v-for="(c, j) in s.Commits"
                :class="{ active: focus === i * 1000000 + j }"
                @click="
                  focus = i * 1000000 + j;
                  view = {
                    s: { ...s, Base: 'single', Tip: c.ID },
                    b: c.Branch,
                  };
                "
              >
                <b>{{ c.Title }}</b
                ><small
                  >{{ short(c.ID) }} · {{ c.Files }} 个文件 · {{ c.Author }} ·
                  {{ c.Date }}</small
                >
              </button>
            </div>
            <div>
              <p v-for="f in s.Files">
                <span>{{ f.Status }}</span
                >　{{ f.Path }} <small>　{{ f.Count }} 次</small>
              </p>
            </div>
          </div>
        </div>
      </template>
      <div v-else-if="!busy" class="range">
        <p>
          {{
            note
              ? "请核对提示后重新试算"
              : "无变化或未选分支，且无待发消息。不会生成文件。"
          }}
        </p>
        <button disabled>生成交接包</button>
      </div>
    </template>
    <p v-else-if="tab === 2">
      尚无代码导入记录。控制包处理记录可在「操作记录」查看。
    </p>
    <template v-else
      ><p v-if="!sent.length">尚未生成交接包</p>
      <div class="range" v-for="b in sent">
        <div class="bar">
          <h3>
            #{{ b.Manifest.Sequence }}　{{ b.Name || "控制消息" }} ·
            {{ b.Size }} B
          </h3>
          <span>{{ b.Transferred ? "已转交" : "已生成 · 未标记转交" }}</span
          ><button class="push" :disabled="busy" @click="retrieve(b, false)">
            重取原件</button
          ><button
            :disabled="busy || !!b.Transferred"
            @click="retrieve(b, true)"
          >
            标记已转交
          </button>
        </div>
        <p class="scope-path">{{ b.Path }}</p>
        <p v-for="m in b.Manifest.Messages">{{ m.Kind }} · {{ m.Branch }}</p>
        <small>{{ b.Manifest.Created }} · SHA-256 {{ b.Digest }}</small>
        <details v-for="(s, i) in b.Ranges">
          <summary>
            {{ b.Manifest.Items[0].Heads[i].Branch }}　{{ short(s.Base) }} →
            {{ short(s.Tip) }}　{{ s.Files.length }} 个文件　{{
              replies[
                b.Replies[b.Project + "/" + b.Manifest.Items[0].Heads[i].Branch]
              ] || "对端未确认"
            }}
          </summary>
          <button
            v-if="b.Project === id"
            @click="view = { s, b: b.Manifest.Items[0].Heads[i].Branch }"
          >
            查看固定范围
          </button>
          <p v-for="f in s.Files">{{ f.Path }} · {{ f.Count }} 次</p>
        </details>
      </div></template
    >
    <Viewer
      v-if="view && project"
      :project="project"
      :branch="view.b"
      :tip="view.s.Tip"
      :fixed="view.s.Base"
      initial=""
      :history="[]"
      @close="view = undefined"
    />
  </article>
</template>
<style scoped>
.exchange {
  max-width: 1480px;
  width: 100%;
  margin: 0 auto;
}
.bar,
.warn,
.metrics {
  flex-wrap: wrap;
  gap: 12px;
}
.tabs,
.tools,
.actions {
  margin: 16px 0;
}
.active {
  background: #e9f1ff;
  color: #1956bd;
  border-color: #9bbbf1;
}
.range,
.metrics,
.warn,
[role="status"] {
  border: 1px solid #dae3ef;
  border-radius: 9px;
  padding: 14px;
  margin: 12px 0;
  overflow-wrap: anywhere;
}
.metrics,
.warn {
  display: flex;
  justify-content: space-between;
  align-items: center;
  background: #eff5ff;
}
.warn {
  background: #fff5df;
  color: #805215;
  border-color: #f2d291;
  justify-content: flex-start;
}
[role="status"] {
  background: #edf9f4;
}
input[type="number"] {
  width: 125px;
}
.columns {
  display: grid;
  grid-template-columns: 43% 1fr;
  gap: 12px;
  margin-top: 12px;
}
.columns > div {
  overflow: auto;
  max-height: 240px;
}
.columns button {
  display: grid;
  text-align: left;
  justify-content: start;
  gap: 4px;
  white-space: normal;
  width: 100%;
  border: 0;
}
small {
  font-size: 12px;
  color: #586e89;
}
p,
summary {
  padding: 7px 0;
}
summary,
label {
  cursor: pointer;
}
.columns p {
  border-bottom: 1px solid #edf1f7;
}
.columns span {
  color: #2158a8;
}
</style>


