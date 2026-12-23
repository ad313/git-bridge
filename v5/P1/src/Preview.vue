<script setup lang="ts">
import { computed, ref, onMounted } from 'vue'
import { summarize, type Entry } from './model'
import { prefs, px, reset } from './session'
import Files from './Files.vue'
import Confirm from './Confirm.vue'
import Split from './Split.vue'
const props = defineProps<{ entry: Entry }>()
const emit = defineEmits(['save', 'close'])
const { out, history, project, desk, branch } = props.entry
const scope = history
  ? out
    ? 'outHistory'
    : 'inHistory'
  : out
    ? 'export'
    : 'import'
const heading =
  desk && !history && !out
    ? '回交包导入预览'
    : (out ? '导出' : '导入') + (history ? '详情' : '预览')
const picks = ref([branch]),
  mode = ref(desk ? 0 : 2),
  panel = ref<HTMLDialogElement>(),
  ask = ref('')
const items = computed(() =>
  history
    ? props.entry.items
    : out
      ? project.branches
          .filter((b) => picks.value.includes(b))
          .flatMap((b) =>
            project
              .rows(b, false, true)
              .slice(0, b === 'main' ? 0 : b === 'develop' ? 2 : 1),
          )
      : desk
        ? project.rows(branch, false, true).slice(0, 2)
        : project.rows(branch, true),
)
const local = computed(() =>
  mode.value ? project.rows(branch).slice(0, 2) : [],
)
const group = ref(!out && !history && !desk ? 'conflicts' : 'all'),
  sel = ref(-1)
const commits = computed(() =>
  group.value === 'local' ? local.value : items.value,
)
const all = computed(() => summarize(commits.value))
const conflicts = computed(() =>
  all.value.filter((f) => f.status === 'M' || f.status === 'D').slice(0, 3),
)
const chosen = computed(() => commits.value[sel.value])
const role = desk ? '服务端' : '客户端',
  peer = desk ? '客户端' : '服务端'
function select(g: string) {
  group.value = g
  sel.value = -1
}
function switchMode(i: number) {
  mode.value = i
  select(i === 2 ? 'conflicts' : 'all')
}
function save() {
  const data = {
    ...props.entry,
    history: true,
    branch: [...new Set(items.value.map((r) => r.branch))].join('、'),
    items: items.value,
  }
  emit('save', data)
  panel.value!.close()
}
onMounted(() => panel.value!.showModal())
</script>
<template>
  <dialog ref="panel" id="modal" @close="$emit('close')">
    <div
      class="compare"
      :class="{
        maximized: prefs[scope + '.max'],
        outgoing: out,
        archiveView: history,
      }"
      :style="{ '--commitRatio': px(scope + '.ratio') }"
    >
      <div class="bar">
        <h2>{{ heading }}</h2>
        <em>{{ history ? '只读' : out ? '增量包 · .gbx' : '模拟验签通过' }}</em
        ><small class="push"
          >{{ project.name }} ·
          {{
            history ? entry.batch : out ? role + ' → ' + peer : branch + '.gbx'
          }}</small
        ><button @click="reset(scope)">恢复默认布局</button
        ><button @click="prefs[scope + '.max'] = !prefs[scope + '.max']">
          {{ prefs[scope + '.max'] ? '还原' : '最大化' }}
        </button>
      </div>
      <div class="bar scenarios" v-if="!out && !history">
        <b>演示场景</b
        ><button
          v-for="(v, i) in desk
            ? ['直接快进', '服务端有新提交', '双方存在冲突']
            : ['直接快进', '自动合并', '手动解决冲突']"
          :key="v"
          :class="{ active: mode === i }"
          @click="switchMode(i)"
        >
          {{ i + 1 }}　{{ v }}
        </button>
      </div>
      <div class="ends">
        <div>
          <b class="blue"
            >{{ out ? role : peer }} ·
            {{ out ? '本次导出' : desk ? '回交包' : '交接包' }}</b
          ><code>{{ items[0]?.branch || '—' }} @ {{ items[0]?.id || '—' }}</code
          >{{ items[0]?.t || '没有待导出提交' }}
        </div>
        <div>
          <b>{{
            history
              ? '交接状态'
              : out
                ? peer + ' · 最近已知版本'
                : role + (desk ? ' · 目标分支' : ' · 本地分支')
          }}</b
          ><template v-if="history"
            ><p>
              模拟记录 · {{ items.length }} 条提交 · {{ all.length }} 个文件
            </p></template
          ><template v-else
            ><code
              >{{ items[0]?.branch || branch }} @
              {{
                project.rows(items[0]?.branch || branch)[
                  out
                    ? items.filter((v) => v.branch === items[0]?.branch).length
                    : desk && !mode
                      ? 2
                      : 0
                ]?.id || '—'
              }}</code
            >{{
              project.rows(items[0]?.branch || branch)[
                out
                  ? items.filter((v) => v.branch === items[0]?.branch).length
                  : desk && !mode
                    ? 2
                    : 0
              ]?.t
            }}</template
          >
        </div>
      </div>
      <template v-if="out && !history"
        ><div class="bar">
          <b>导出分支</b
          ><label v-for="b in project.branches" :key="b"
            ><input
              type="checkbox"
              name="pick"
              :value="b"
              v-model="picks"
              @change="select('all')"
            />
            {{ b }}</label
          >
        </div>
        <div class="bar scenarios">
          <b
            >待导出提交 · {{ items.length }}　 /　已选
            {{ picks.length }} 个分支</b
          ><small class="push">按最近收到的快照或回执估算</small>
        </div></template
      >
      <div v-if="!history && !out" class="bar">
        <button :class="{ active: group === 'all' }" @click="select('all')">
          {{ desk ? '回交提交' : '包内新增' }} {{ items.length }}</button
        ><button
          :class="{ active: group === 'local' }"
          @click="select('local')"
        >
          {{ desk ? '服务端新增' : '本地独有' }} {{ local.length }}</button
        ><button
          v-if="mode === 2"
          :class="{ active: group === 'conflicts' }"
          @click="select('conflicts')"
        >
          冲突文件 {{ conflicts.length }}</button
        ><small class="push"
          >共同提交　{{
            project.rows(branch)[desk ? 2 : local.length]?.id
          }}</small
        ><em :class="{ tag: mode }">{{ mode ? '分支已分叉' : '可快进' }}</em>
      </div>
      <div class="inspect">
        <div>
          <button
            class="summaryButton"
            :class="{ selected: sel === -1 && group !== 'conflicts' }"
            @click="select(group === 'local' ? 'local' : 'all')"
          >
            <b>全部变更文件　{{ all.length }}</b
            ><small
              >{{ group === 'local' ? '本地独有' : '本次交接包' }} ·
              {{ commits.length }} 条提交</small
            >
          </button>
          <template v-if="group === 'conflicts'"
            ><button
              v-for="(f, i) in conflicts"
              :key="f.path"
              :class="{ selected: Math.max(sel, 0) === i }"
              @click="sel = i"
            >
              {{ f.path }}<small class="red">双方修改</small>
            </button></template
          >
          <template v-else
            ><button
              v-for="(r, i) in commits"
              :key="i"
              :class="{ selected: sel === i }"
              @click="sel = i"
            >
              <b>{{ r.t }}</b
              ><small
                >{{ r.branch }} · {{ r.id }} ·
                {{ r.files.length }} 个文件</small
              ><small>{{ r.author }}　{{ r.date }}</small>
            </button></template
          >
        </div>
        <Split
          :field="scope + '.ratio'"
          label="调整提交列表和变更文件宽度"
          class="previewGrip"
        />
        <div id="paths" v-if="group === 'conflicts'">
          <b class="red">冲突文件 · 双方修改</b>
          <p>{{ conflicts[Math.max(sel, 0)]?.path }}</p>
          <div class="conflictSides">
            <div v-for="k in [0, 1]" :key="k">
              <small>{{ k ? peer : role }}</small
              ><code>{{
                conflicts[Math.max(sel, 0)]?.lines
                  .filter(Array.isArray)
                  .map((l) => l[k])
                  .filter(Boolean)
                  .join('\n') || '此处无内容'
              }}</code>
            </div>
          </div>
        </div>
        <Files
          v-else-if="all.length"
          :key="group + sel"
          :files="chosen?.files || all"
          :summary="!chosen"
          :multi="new Set(commits.map((c) => c.branch)).size > 1"
          :title="
            project.name +
            ' · ' +
            (chosen ? chosen.id + ' ' + chosen.t : '全部变更文件')
          "
          :source="history ? heading : '预览'"
        />
        <div v-else id="paths">没有新增提交</div>
      </div>
      <div class="bar actions">
        <small class="note">{{
          history
            ? '只读 · 固定交接范围'
            : out
              ? '预计 ' + items.length * 24 + ' KB · 模拟数据'
              : desk
                ? '仅接收回交包，写入裸库前需单独复核。'
                : '仅导入快照，工作区保持不变。'
        }}</small
        ><button class="push" @click="panel?.close()">
          {{ history ? '关闭' : '取消' }}</button
        ><button
          v-if="!history"
          :class="{ primary: out }"
          :disabled="!items.length"
          @click="
            ask = out ? '生成交接包' : desk ? '仅导入回交包' : '仅导入快照'
          "
        >
          {{
            out ? '生成交接包' : desk ? '仅导入回交包' : '仅导入快照'
          }}</button
        ><button
          v-if="!history && !out"
          class="primary"
          @click="
            ask = desk
              ? '导入并复核'
              : ['导入并快进', '导入并自动合并', '导入并准备合并'][mode]
          "
        >
          {{
            desk
              ? '导入并复核'
              : ['导入并快进', '导入并自动合并', '导入并准备合并'][mode]
          }}
        </button>
      </div>
    </div>
    <button class="windowClose" aria-label="关闭预览" @click="panel?.close()">
      ×
    </button>
    <Confirm
      v-if="ask"
      :title="ask"
      :text="
        project.name +
        ' · ' +
        items.length +
        ' 条提交。仅添加本次会话的模拟历史，不读写仓库或文件。'
      "
      @close="ask = ''"
      @ok="save"
    />
  </dialog>
</template>
