<script setup lang="ts">
import {
  computed,
  ref,
  onMounted,
  onBeforeUnmount,
  shallowRef,
  nextTick,
} from "vue";
import {
  host,
  errorText,
  type Commit,
  type Project,
  type Scope,
  type Block,
} from "./api";
const props = defineProps<{
  project: Project;
  branch: string;
  tip: string;
  initial: string; fixed?:string;
  history: Commit[];
}>();
defineEmits<{ close: [] }>();
const dialog = ref<HTMLDialogElement>(),
  body = ref<HTMLElement>(),
  list = ref<HTMLElement>();
const origins = ["导入预览", "导出预览", "导入详情", "导出详情"];
const other = ref(""),
  commitPage = ref(0),
  horizontal = ref(0);
const origin = ref(origins[0]),
  base = ref(props.fixed || (props.initial ? "single" : "empty")),
  single = ref("");
const all = shallowRef<Scope>(),
  scope = shallowRef<Scope>(),
  block = shallowRef<Block>();
const index = ref(0),
  file = computed(() => scope.value?.Files[index.value]),
  stop = ref(0),
  offset = ref(0),
  first = ref(0);
const width = ref(276),
  hidden = ref(false),
  full = ref(false),
  message = ref(""),
  busy = ref(false);
const source = computed(
  () =>
    all.value?.Commits.find((c) => c.ID === single.value)?.Branch ||
    props.branch,
);
const before = computed(() => (single.value ? "single" : base.value)),
  after = computed(() => single.value || props.tip);
const short = (id: string) => (id === "empty" ? "空树" : id.slice(0, 10));
let request = "";
function cancel() {
  if (request) void host().CancelRead(request);
  request = "";
  busy.value = false;
}
async function read<T>(fn: (id: string) => Promise<T>) {
  cancel();
  message.value = "";
  busy.value = true;
  const id = (request = crypto.randomUUID());
  try {
    const value = await fn(id);
    if (request === id) return value;
  } catch (err) {
    if (request === id) message.value = errorText(err);
  } finally {
    if (request === id) {
      request = "";
      busy.value = false;
    }
  }
}
async function range(commit = "", reset = false) {
  cancel();
  const preferred = reset ? props.initial : file.value?.Path;
  if (reset) {
    all.value = undefined;
    commitPage.value = 0;
  }
  single.value = commit;
  scope.value = undefined;
  block.value = undefined;
  const result =
    (!commit && all.value) ||
    (await read((id) =>
      host().Scope(
        id,
        props.project.Card.Id,
        source.value,
        before.value,
        after.value,
        before.value === "single" ? "" : other.value,
      ),
    ));
  if (!result) return;
  if (!commit) all.value = result;
  scope.value = result;
  first.value = 0;
  if (result.Files.length)
    await choose(
      Math.max(
        0,
        result.Files.findIndex((f) => f.Path === preferred),
      ),
    );
}
async function chunk(start: number) {
  const path = file.value?.Path;
  if (!path) return;
  const result = await read((id) =>
    host().Lines(
      id,
      props.project.Card.Id,
      file.value!.Branch,
      before.value,
      file.value!.Tip,
      path,
      start,
    ),
  );
  if (result) {
    offset.value = start;
    block.value = result;
  }
}
async function choose(i: number) {
  horizontal.value = 0;
  index.value = i;
  block.value = undefined;
  offset.value = stop.value = 0;
  if (body.value) body.value.scrollTop = body.value.scrollLeft = 0;
  if (list.value) list.value.scrollTop = Math.max(0, i * 64 - 128);
  await chunk(0);
}

function scroll() {
  if (!body.value || !block.value) return;
  const top = Math.floor(body.value.scrollTop / 24);
  const stops = block.value.Stops;
  if (stops.length && Math.abs(stops[stop.value] - top) > 35) {
    let lo = 0,
      hi = stops.length;
    while (lo < hi) {
      const mid = (lo + hi) >> 1;
      if (stops[mid] <= top) lo = mid + 1;
      else hi = mid;
    }
    stop.value = Math.max(0, lo - 1);
  }

  if (
    !busy.value &&
    !message.value &&
    (top < offset.value || top + 60 > offset.value + 256)
  ) {
    void chunk(Math.max(0, top - 80)).then(() => {
      if (block.value) scroll();
    });
  }
}
async function jump(i: number) {
  const row = block.value!.Stops[i];
  stop.value = i;
  if (body.value) body.value.scrollTop = Math.max(0, row - 4) * 24;
  await nextTick();
}
function pan(e: WheelEvent) {
  if (!e.deltaX && !e.shiftKey) return;
  e.preventDefault();
  horizontal.value = Math.max(
    0,
    Math.min(maxPan.value, horizontal.value + (e.deltaX || e.deltaY)),
  );
}
const maxPan = computed(
  () =>
    Math.max(
      0,
      ...(block.value?.Rows || []).map(
        (r) => Math.max(r.Before.length, r.After.length) * 14 + 80,
      ),
    ) - Math.max(0, (body.value?.clientWidth || 600) / 2),
);
function drag(e: PointerEvent) {
  const el = e.currentTarget as HTMLElement;
  el.setPointerCapture(e.pointerId);
  el.onpointermove = (ev) =>
    (width.value = Math.max(
      165,
      Math.min(
        innerWidth * 0.44,
        ev.clientX - dialog.value!.getBoundingClientRect().left - 18,
      ),
    ));
  el.onlostpointercapture = () => (el.onpointermove = null);
}
onMounted(() => {
  dialog.value!.showModal();
  void range("", true);
});
onBeforeUnmount(() => {
  cancel();
});
</script>
<template>
  <dialog
    ref="dialog"
    class="viewer"
    :class="{ full }"
    @cancel.prevent="$emit('close')"
  >
    <div class="bar">
      <h2>{{ project.Name }}　/　{{ branch }}</h2>
      <strong class="filename" :title="file?.Path"
        >{{ file?.Branch !== branch ? file?.Branch : String() }}
        {{ file?.Path }}</strong
      ><span v-if="file">{{ file.Count }} 次提交</span>
      <button class="push" @click="full = !full">
        {{ full ? "还原" : "放大" }}</button
      ><button @click="$emit('close')">关闭</button>
    </div>
    <div class="bar controls">
      <strong v-if="fixed">固定基线 {{ short(fixed) }}</strong><label v-else
        >共同基线
        <select v-model="base" @change="range('', true)">
          <option value="single">工作区 · 单提交</option>
          <option value="empty">首次快照 · 空树</option>
          <option v-for="c in history" :key="c.ID" :value="c.ID">
            {{ short(c.ID) }} · {{ c.Subject }}
          </option>
        </select></label
      >
      <span>→ 来源 {{ short(tip) }}</span>
      <template v-if="!fixed && base !== 'single'"
        ><select
          aria-label="附加分支"
          v-model="other"
          @change="range(String(), true)"
        >
          <option value="">仅当前分支</option>
          <option
            v-for="b in project.Card.Rule.Branches.filter((b) => b !== branch)"
            :key="b"
            :value="b"
          >
            同时比较 {{ b }}
          </option></select
        ><small class="push">只读范围</small
        ><button
          v-for="name in origins"
          :key="name"
          :class="{ active: origin === name }"
          @click="
            origin = name;
            range('', true);
          "
        >
          {{ name }}
        </button></template
      >
    </div>
    <div class="bar controls" v-if="scope">
      <select
        v-if="base !== 'single'"
        aria-label="提交范围"
        :value="single"
        @change="range(($event.target as HTMLSelectElement).value)"
      >
        <option value="">全部 · {{ all?.Commits.length }} 条提交</option>
        <option
          v-for="c in all?.Commits.slice(
            commitPage * 100,
            commitPage * 100 + 100,
          )"
          :key="c.ID"
          :value="c.ID"
        >
          {{ short(c.ID) }} · {{ c.Title }}
        </option>
      </select>
      <template v-if="all && all.Commits.length > 100"
        ><button :disabled="!commitPage" @click="commitPage--">上页</button
        >{{ commitPage + 1 }} / {{ Math.ceil(all.Commits.length / 100)
        }}<button
          :disabled="(commitPage + 1) * 100 >= all.Commits.length"
          @click="commitPage++"
        >
          下页
        </button></template
      ><b>{{ scope.Files.length }} 个涉及文件　{{ scope.Net }} 个净变化</b
      ><span>{{ scope.Changes }} 次路径变更</span>
      <small v-if="before === 'single'" class="filename"
        >父提交 {{ scope.Commits[0]?.Parents || "无" }}</small
      >
      <button class="push" @click="hidden = !hidden">
        {{ hidden ? "展开文件" : "收折文件" }}
      </button>
    </div>
    <div v-if="message || busy" class="bar feedback" role="status">
      {{ message || "正在读取 Git 对象…"
      }}<button
        v-if="busy"
        @click="
          cancel();
          message = '已取消读取';
        "
      >
        取消</button
      ><button v-else @click="range(single)">重试</button>
    </div>
    <div class="pane" v-if="scope?.Files.length">
      <div
        v-show="!hidden"
        class="files"
        ref="list"
        :style="{ width: width + 'px' }"
        @scroll="first = Math.max(0, Math.floor(list!.scrollTop / 64) - 4)"
      >
        <div
          :style="{
            height: scope.Files.length * 64 + 'px',
            paddingTop: first * 64 + 'px',
          }"
        >
          <button
            v-for="(f, i) in scope.Files.slice(first, first + 36)"
            :key="f.Branch + String.fromCharCode(0) + f.Path"
            :class="{ active: index === first + i }"
            :title="f.Path"
            @click="choose(first + i)"
          >
            <code>{{ f.Path }}</code
            ><small
              >{{ f.Status }}　·　{{ f.Count }} 次　·　{{ f.Branch }}</small
            >
          </button>
        </div>
      </div>
      <div
        v-show="!hidden"
        class="grip"
        @pointerdown="drag"
        @dblclick="width = 276"
      ></div>
      <section>
        <div class="bar tools">
          <button :disabled="!index" @click="choose(index - 1)">上一文件</button
          >{{ index + 1 }} / {{ scope.Files.length
          }}<button
            :disabled="index + 1 >= scope.Files.length"
            @click="choose(index + 1)"
          >
            下一文件
          </button>
          <button
            class="push"
            :disabled="!stop || !block"
            @click="jump(stop - 1)"
          >
            上一差异</button
          >{{ block?.Stops.length ? stop + 1 : 0 }} /
          {{ block?.Stops.length || 0
          }}<button
            :disabled="!block || stop + 1 >= block.Stops.length"
            @click="jump(stop + 1)"
          >
            下一差异
          </button>
        </div>
        <div class="pair labels">
          <b :title="scope.Base"
            >{{ before === "single" ? "修改前" : "交接前" }}　{{
              short(scope.Base)
            }}　<span v-if="block && !block.Note">−{{ block.Deleted }}</span></b
          ><b :title="file?.Tip"
            >{{ before === "single" ? "修改后" : "交接后" }}　{{
              short(file?.Tip || scope.Tip)
            }}　<span v-if="block && !block.Note">+{{ block.Added }}</span></b
          >
        </div>
        <template v-if="block?.Note"
          ><h3>{{ block.Note }}</h3>
          <div class="pair meta">
            <div v-for="(o, i) in [block.Left, block.Right]" :key="i">
              <template v-if="o.ID"
                >存在 · {{ o.Mode }} ·
                {{ o.Size < 0 ? "大小未知" : o.Size + " 字节" }}
                <p>{{ o.ID }}</p></template
              ><template v-else>不存在</template>
            </div>
          </div></template
        >
        <div
          ref="body"
          class="lines"
          @scroll="scroll"
          @wheel="pan"
          :style="{ '--pan': -horizontal + 'px' }"
        >
          <div
            v-if="block"
            :style="{
              height: block.Total * 24 + 'px',
              paddingTop: offset * 24 + 'px',
            }"
          >
            <div
              v-for="(r, i) in block.Rows"
              :key="offset + i"
              class="pair line"
              :class="{ changed: r.Changed }"
            >
              <code :class="{ blank: !r.L }"
                ><i>{{ r.L || "" }} {{ r.Changed && r.L ? "−" : " " }}</i
                >{{ r.Before.replace(/\n$/, "") }}</code
              >
              <code :class="{ blank: !r.R }"
                ><i>{{ r.R || "" }} {{ r.Changed && r.R ? "+" : " " }}</i
                >{{ r.After.replace(/\n$/, "") }}</code
              >
            </div>
          </div>
        </div>
        <input
          v-if="maxPan > 0"
          aria-label="水平滚动"
          type="range"
          min="0"
          :max="maxPan"
          v-model.number="horizontal"
        />
      </section>
    </div>
    <p v-else-if="scope">该范围没有涉及文件。</p>
  </dialog>
</template>
<style scoped>
.viewer[open] {
  width: 95vw;
  max-width: none;
  height: 91vh;
  max-height: none;
  display: flex;
  flex-direction: column;
  padding: 18px;
  gap: 12px;
  overflow: auto;
}
.viewer.full {
  width: 100vw;
  height: 100vh;
  border-radius: 0;
}
h2,
h3 {
  margin: 0;
  font-size: 18px;
}
h3 {
  padding: 22px;
}
.filename,
.files code {
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: pre;
}
.controls {
  flex-wrap: wrap;
}
.controls select {
  max-width: 220px;
}
.active {
  background: #e6efff !important;
  color: #1857bd !important;
  border-color: #aecafe;
}
.pane {
  display: flex;
  flex: 1;
  min-height: 210px;
  border: 1px solid var(--line);
  border-radius: 9px;
  overflow: hidden;
}
.files {
  overflow: auto;
  flex: none;
}
.files button {
  display: block;
  width: 100%;
  height: 64px;
  border: 0;
  border-radius: 0;
  border-bottom: 1px solid #e9eff6;
  text-align: left;
}
.files code {
  display: block;
  margin-bottom: 5px;
}
.files small {
  color: #536581;
}
.grip {
  width: 6px;
  background: #edf1f6;
  cursor: col-resize;
  touch-action: none;
}
.grip:hover {
  background: #89aff7;
}
section {
  display: flex;
  flex-direction: column;
  min-width: 0;
  flex: 1;
}
.tools {
  padding: 10px;
  flex-wrap: wrap;
}
.pair {
  display: grid;
  grid-template-columns: repeat(2, minmax(0, 1fr));
}
.pair > * + * {
  border-left: 1px solid var(--line);
}
.labels {
  background: #f4f7fb;
  border-block: 1px solid var(--line);
}
.labels b,
.meta > div {
  padding: 12px;
  overflow-wrap: anywhere;
}
.labels b:first-child span {
  color: #b72b42;
}
.labels b:last-child span {
  color: #11764a;
}
.lines {
  flex: 1;
  overflow: auto;
  overflow-anchor: none;
}
.line {
  height: 24px;
}
.line code {
  font:
    14px/24px Consolas,
    monospace;
  white-space: pre;
  overflow: hidden;
}
.line i {
  display: inline-block;
  margin-left: var(--pan);
  width: 78px;
  text-align: right;
  padding-right: 12px;
  color: #728097;
  user-select: none;
  font-style: normal;
}
.changed code {
  background: #ffe6e5;
  color: #90233b;
}
.changed code + code {
  background: #dcf8e7;
  color: #126441;
}
.changed .blank {
  background: #f3f5f8;
}
.feedback {
  color: #2158ad;
}
</style>
