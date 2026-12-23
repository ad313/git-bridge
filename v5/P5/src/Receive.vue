<script setup lang="ts">
import { ref, onMounted, onBeforeUnmount, computed } from "vue";
import {
  host,
  errorText,
  type Snapshot,
  type Receipt,
  type Update,
  type Project,
} from "./api";
import Viewer from "./Viewer.vue";
const props = defineProps<{ history: boolean }>();
const emit = defineEmits<{ updated: [] }>();
const preview = ref<Receipt>(),
  plan = ref<Update>(),
  inbox = ref<Snapshot[]>([]),
  busy = ref(false),
  note = ref(""),
  view = ref<Snapshot>(),
  projects = ref<Project[]>([]);
const rows = computed(
  () =>
    preview.value?.Rows ||
    inbox.value.filter(
      (s) => props.history || ["快照已保存", "待补包"].includes(s.Result),
    ),
);
const project = computed(() =>
  projects.value.find((p) => p.Card.Id === view.value?.Project),
);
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
async function load() {
  inbox.value = ((await host().Inbox()) || []).reverse();
}
onMounted(() =>
  run(async () => {
    projects.value = (await host().Device()).Projects;
    await load();
  }),
);
onBeforeUnmount(() => {
  void host().CancelImport();
});
function choose() {
  run(async () => {
    const f = await host().Choose("import");
    if (f.Token) preview.value = await host().InspectImport(f.Token);
  });
}
function cancel() {
  run(async () => {
    await host().CancelImport();
    note.value = plan.value
      ? "已取消更新，快照已保存，可再次检查更新。"
      : "预览已关闭，未接收交接包。";
    plan.value = undefined;
    preview.value = undefined;
  });
}
function accept(s?: Snapshot) {
  run(async () => {
    const token = preview.value!.Token;
    preview.value = undefined;
    await host().AcceptImport(token);
    await load();
    note.value =
      "接收检查完成。快照与补包请求可在导入历史中核对，回执请从待处理页发送。";
    if (s) plan.value = await host().CheckUpdate(s.ID);
  });
}
function check(s: Snapshot) {
  run(async () => {
    plan.value = await host().CheckUpdate(s.ID);
  });
}
function apply() {
  run(async () => {
    const u = plan.value!;
    plan.value = undefined;
    await host().ApplyUpdate(u.Token);
    await load();
    note.value = "工作区已更新，提交和文件树核对一致。";
    emit("updated");
  });
}
</script>
<template>
  <div class="receive">
    <div class="bar">
      <h3>{{ history ? "导入历史" : preview ? "导入预览" : "待更新快照" }}</h3>
      <template v-if="!history && !plan">
        <button
          v-if="!preview"
          class="primary push"
          :disabled="busy"
          @click="choose"
        >
          选择交接包
        </button>
        <template v-else
          ><button class="push" @click="cancel">取消预览</button>
          <button :disabled="busy" @click="accept()">
            {{
              preview.Rows.some((s) => s.Missing?.length)
                ? "接收可用项目并请求补包"
                : "仅导入快照"
            }}
          </button>
          <button
            v-if="
              preview.Rows.length === 1 &&
              !preview.Rows[0].Result &&
              ['首次检出', '可快进'].includes(preview.Rows[0].Status)
            "
            class="primary"
            @click="accept(preview.Rows[0])"
          >
            {{
              preview.Rows[0].Status === "首次检出"
                ? "导入并检出"
                : "导入并快进"
            }}
          </button></template
        >
      </template>
    </div>
    <p role="status" v-if="busy || note">
      {{ busy ? "正在复核签名、对象和本地仓库…" : note }}
    </p>
    <div v-if="preview" class="origin-info">
      服务端指纹　{{ preview.Source }}　·　{{ preview.Size }} B<br />文件
      SHA-256　{{ preview.Digest }}
    </div>
    <div class="confirm" v-if="plan">
      <h3>
        确认{{ plan.Before ? "快进" : "首次检出" }} · {{ plan.Branch }}　/　{{
          plan.Count
        }}
        次提交
      </h3>
      <p>快照已保存。取消后可再次检查更新。</p>
      <code>{{ plan.Before || "空目录" }} → {{ plan.Tip }}</code>
      <div class="bar">
        <button @click="cancel">取消更新</button
        ><button class="primary" @click="apply">
          {{ plan.Before ? "确认快进" : "确认检出" }}
        </button>
      </div>
    </div>
    <p v-if="!rows.length && !busy">
      {{
        history
          ? "尚无接收记录"
          : "暂无待更新快照。选择服务端 .gbx 文件，先在隔离区预览。"
      }}
    </p>
    <article v-for="s in rows" :key="s.ID">
      <div class="bar">
        <h3>{{ s.Name }}　/　{{ s.Branch }}</h3>
        <strong>{{ s.Status }}　{{ s.Result }}</strong>
        <small class="push">#{{ s.Sequence }}　{{ s.Package }}</small>
      </div>
      <div class="versions">
        <span
          >基线　<code>{{ s.Remote.Base || "缺失" }}</code></span
        ><span
          >对端　<code>{{ s.Tip }}</code></span
        ><span
          >本地　<code>{{ s.Local || "尚未检出" }}</code></span
        >
      </div>
      <p v-if="s.Missing?.length">
        缺少 {{ s.Missing.join("、") }}。请求仅携带版本信息。
      </p>
      <p v-if="s.Status === '无共同历史'">
        请核对项目并请求完整历史，禁止强行拼接。
      </p>
      <div class="groups" v-if="s.Remote.Base">
        <div :class="{ danger: s.Conflicts?.length }">
          <b>冲突 · {{ s.Conflicts?.length || 0 }}</b>
          <div v-for="f in s.Conflicts">
            {{ f }}
            <pre>{{ s.Snippets?.[f] }}</pre>
          </div>
        </div>
        <div>
          <b>服务端新增 · {{ s.Remote.Commits.length }} 次提交</b>
          <p v-for="f in s.Remote.Files">
            {{ f.Status }}　{{ f.Path }} × {{ f.Count }}
          </p>
        </div>
        <div>
          <b>本地独有 · {{ s.Own.Commits?.length || 0 }} 次提交</b>
          <p v-for="f in s.Own.Files">{{ f.Status }}　{{ f.Path }}</p>
        </div>
      </div>
      <div class="bar">
        <button v-if="s.Remote.Base" @click="view = s">
          全部文件与提交对比
        </button>
        <button
          v-if="!preview && !plan && s.Result === '快照已保存'"
          class="primary push"
          @click="check(s)"
        >
          检查更新
        </button>
      </div>
    </article>
    <Viewer
      v-if="view && project"
      :project="project"
      :branch="view.Branch"
      :tip="view.Tip"
      :fixed="view.Remote.Base"
      initial=""
      :history="[]"
      @close="view = undefined"
    />
  </div>
</template>
<style scoped>
.receive {
  padding: 6px 0 24px;
  overflow-wrap: anywhere;
}
.bar {
  gap: 12px;
  flex-wrap: wrap;
  margin: 12px 0;
}
article,
.confirm,
.origin-info,
[role="status"] {
  border: 1px solid #d7e1ef;
  border-radius: 10px;
  padding: 10px 18px;
  margin: 14px 0;
  background: white;
}
.origin-info,
.confirm,
[role="status"] {
  background: #f0f6ff;
  line-height: 1.9;
}
.groups,
.versions {
  display: grid;
  grid-template-columns: repeat(auto-fit, minmax(min(300px, 100%), 1fr));
  gap: 12px;
  margin: 16px 0;
}
.groups > div {
  border-radius: 8px;
  background: #f5f8fc;
  padding: 14px;
  max-height: 240px;
  overflow: auto;
}
.groups .danger {
  background: #fff1e7;
  color: #873807;
}
pre {
  white-space: pre-wrap;
}
small,
.versions,
.origin-info {
  color: #526682;
  font-size: 12px;
}
strong {
  color: #17664d;
}
p {
  padding: 7px 0;
}
code {
  user-select: text;
}
</style>

