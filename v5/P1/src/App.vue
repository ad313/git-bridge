<script setup lang="ts">
import { ref, shallowRef, computed, defineAsyncComponent } from 'vue'
import { type Project, type Entry, summarize, preview } from './model'
import { progress, notice, run, cancel, prefs, px, reset } from './session'
import Icon from './Icon.vue'
import Split from './Split.vue'
import Sidebar from './Sidebar.vue'
import Workspace from './Workspace.vue'
const Preview =
  import.meta.env.MODE === 'preview'
    ? defineAsyncComponent(() => import('./Preview.vue'))
    : null
const resetLabel = import.meta.env.MODE === 'preview' ? '重置演示数据' : ''
const clientLabel = import.meta.env.MODE === 'preview' ? '客户端 ⇄' : ''
const serverLabel = import.meta.env.MODE === 'preview' ? '服务端 ⇄' : ''
import Confirm from './Confirm.vue'
const props = defineProps<{ projects: Project[] }>()
const tabs = ['工作区', '交接包', '操作记录', '设备与存储']
const project = shallowRef<Project | undefined>(props.projects[0]),
  branch = ref(project.value?.current || '')
const desk = ref(false),
  page = ref(0),
  info = ref(''),
  entry = shallowRef<Entry>()
const records = shallowRef<Entry[]>([]),
  filter = ref(0),
  query = ref(''),
  role = ref('')
const filtered = computed(() =>
  records.value.filter(
    (e) =>
      (filter.value === 2 || Number(e.out) === filter.value) &&
      (!role.value || (e.desk ? '服务端' : '客户端') === role.value) &&
      JSON.stringify([e.project.name, e.items, e.batch])
        .toLowerCase()
        .includes(query.value.toLowerCase()),
  ),
)
function go(n: number) {
  cancel()
  notice.value = ''
  page.value = n
}
function switchRole() {
  go(0)
  desk.value = !desk.value
  branch.value = project.value?.current || ''
}
function select(p: Project, b: string) {
  go(0)
  run('view', () => {
    project.value = p
    branch.value = b
  })
}
function open(out: boolean) {
  if (project.value && !progress.value)
    entry.value = {
      project: project.value,
      desk: desk.value,
      out,
      branch: branch.value,
      batch: '',
      items: [],
      history: false,
    }
}
function save(e: Entry) {
  records.value = [
    {
      ...e,
      batch:
        (e.out ? 'OUT-' : 'IN-') +
        String(records.value.length + 1).padStart(4, '0'),
    },
    ...records.value,
  ]
  go(1)
  notice.value = '已添加模拟记录，未写入文件或仓库。'
}
function done() {
  if (resetLabel && info.value === resetLabel) {
    records.value = []
    desk.value = false
    project.value = props.projects[0]
    branch.value = project.value?.current || ''
    go(0)
  } else notice.value = '已关闭预览，未更改任何设置或仓库。'
  info.value = ''
}
function history(n: number) {
  go(2)
  filter.value = n
  query.value = ''
  role.value = ''
}
</script>
<template>
  <header id="topbar">
    <button
      id="sidebarToggle"
      aria-label="切换侧栏"
      @click="prefs['work.fold'] = !prefs['work.fold']"
    >
      ☰
    </button>
    <div class="bar brand">
      <Icon name="branch" :size="29" /><strong>GitBridge</strong>
    </div>
    <nav>
      <button
        v-for="(t, i) in tabs"
        :key="t"
        :class="{ active: page === i }"
        @click="go(i)"
      >
        <Icon :name="['repo', 'box', 'time', 'pc'][i]" />{{ t }}
      </button>
    </nav>
    <button id="resetWork" class="push" @click="reset('work')">
      恢复默认布局
    </button>
    <button v-if="preview" @click="switchRole">
      <Icon name="pc" />{{ desk ? serverLabel : clientLabel }}
    </button>
  </header>
  <section
    :class="{ railClosed: prefs['work.fold'] }"
    :style="{
      '--sidebar': px('work.sidebar'),
      '--lower': px('work.lower'),
      '--summary': px('work.summary'),
    }"
  >
    <Sidebar
      :projects="projects"
      :project="project"
      :branch="branch"
      :desk="desk"
      @select="select"
      @info="info = $event"
    />
    <Split field="work.sidebar" label="调整侧栏宽度" />
    <main id="work">
      <Workspace
        v-if="project && page === 0"
        :key="project.name + branch + desk"
        :project="project"
        :branch="branch"
        :desk="desk"
        @info="info = $event"
        @open="open"
      />
      <article v-if="!project && page === 0">
        <h2>工作区</h2>
        <p>暂无项目。当前版本仅提供界面预览，尚未接入仓库。</p>
        <button @click="go(3)">设备与存储</button>
      </article>
      <article v-if="page">
        <div class="bar heading">
          <h2>{{ tabs[page] }}</h2>
          <button class="push" @click="go(0)">返回工作区</button>
        </div>
        <template v-if="page === 1"
          ><div class="bar">
            <button :disabled="!project" @click="open(false)">导入交接包</button
            ><button class="primary" :disabled="!project" @click="open(true)">
              导出交接包</button
            ><button class="push" @click="history(0)">导入历史</button
            ><button @click="history(1)">导出历史</button>
          </div>
          <h3>待处理</h3>
          <div class="item bar">
            {{
              project
                ? project.name + (desk ? ' · 回交包' : ' · 离线快照')
                : '暂无待处理项目'
            }}<button class="push" v-if="project" @click="open(false)">
              {{ desk ? '复核回交' : '检查更新' }}
            </button>
          </div>
          <h3>发件箱</h3>
          <p v-if="!records.some((r) => r.out)" class="muted">
            暂无已生成的交接包
          </p>
          <div
            v-for="e in records.filter((r) => r.out)"
            :key="e.batch"
            class="item bar"
          >
            {{ e.project.name }} · {{ e.branch }}　{{ e.batch
            }}<button class="push" @click="entry = e">查看详情</button>
          </div></template
        >
        <template v-else-if="page === 2"
          ><div class="logTools">
            <button
              v-for="(t, i) in ['导入历史', '导出历史', '全部操作']"
              :key="t"
              :class="{ active: filter === i }"
              @click="history(i)"
            >
              {{ t }} ·
              {{
                records.filter((e) => i === 2 || Number(e.out) === i).length
              }}</button
            ><select v-model="role" aria-label="角色">
              <option value="">全部角色</option>
              <option>客户端</option>
              <option>服务端</option></select
            ><input
              class="push"
              type="search"
              placeholder="搜索编号、项目、分支、提交或路径"
              v-model="query"
            />
          </div>
          <div v-if="!filtered.length" class="item">
            未找到匹配记录。{{
              preview ? '模拟导入或导出后，可在此查看提交和文件。' : ''
            }}
          </div>
          <div v-for="e in filtered" :key="e.batch" class="importRow">
            <div class="summary">
              <b>{{ e.batch }}　{{ e.project.name }} · {{ e.branch }}</b
              ><small
                >{{ e.desk ? '服务端' : '客户端' }} ·
                {{ e.out ? '导出' : '导入' }} · {{ e.items.length }} 条提交 ·
                {{ summarize(e.items).length }} 个文件</small
              >
            </div>
            <button @click="entry = e">查看详情</button>
          </div></template
        >
        <template v-else
          ><h3>设备配对</h3>
          <div class="bar item">
            {{ project ? '客户端　⇄　服务端' : '尚未配对'
            }}<em v-if="project">已配对</em
            ><button class="push" @click="info = '配对流程'">配对流程</button>
          </div>
          <h3>项目授权 · .gbpair</h3>
          <div class="bar item">
            <button @click="info = desk ? '导出项目授权' : '导入项目授权'">
              {{ desk ? '导出项目授权' : '导入项目授权' }}
            </button>
          </div>
          <h3>本机存储</h3>
          <div class="bar item">
            {{
              project
                ? '离线快照 246 MB　　交接包 18 MB　　可清理缓存 32 MB'
                : '暂无存储数据'
            }}<button
              class="push"
              :disabled="!project"
              @click="info = '清理预览'"
            >
              清理预览
            </button>
          </div></template
        >
      </article>
    </main>
  </section>
  <footer id="bridgeFooter">
    <span :class="{ green: project }">{{
      project ? '●　设备已配对' : '○　未配对'
    }}</span
    >　{{ project ? (desk ? '本地测试裸库' : '工作区干净') : '未绑定仓库'
    }}<span class="push" role="status">{{
      progress ||
      notice ||
      (preview ? 'P1 界面预览　·　模拟数据' : 'P1 界面预览')
    }}</span
    ><button v-if="progress" @click="cancel">取消</button
    ><button v-if="preview" id="resetDemo" @click="info = resetLabel">
      {{ resetLabel }}
    </button>
  </footer>
  <Preview
    v-if="Preview && entry"
    :entry="entry"
    @close="entry = undefined"
    @save="save"
  />
  <Confirm
    v-if="info"
    :title="info"
    :text="
      resetLabel && info === resetLabel
        ? '清空本次会话的模拟历史及选择？'
        : info === '配对流程'
          ? '服务端导出邀请 → 客户端核对指纹并应答 → 服务端核对指纹。当前仅预览。'
          : (project?.name || '') +
            '　' +
            branch +
            ' · 当前仅预览，不执行实际操作。'
    "
    @close="info = ''"
    @ok="done"
  />
</template>
