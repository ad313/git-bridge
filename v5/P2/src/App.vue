<script setup lang="ts">
import { computed, onMounted, ref, watch } from 'vue'
import { errorText, host, type Device, type Project, type Status } from './api'
import { notice, prefs, px, reset } from './session'
import Split from './Split.vue'
import Icon from './Icon.vue'
import Workspace from './Workspace.vue'
import Manager from './Manager.vue'
import SettingsDialog from './SettingsDialog.vue'

const tabs = ['工作区', '交接包', '操作记录', '设备与存储']
const device = ref<Device>(), page = ref(3), selected = ref(''), branch = ref('')
const status = ref<Status>(), statusError = ref(''), startupError = ref('')
const modal = ref(''), generation = ref(0), logQuery = ref('')
const projects = computed(() => device.value?.Projects.filter((p) => !p.Disabled) || [])
const project = computed(() => projects.value.find((p) => p.Card.Id === selected.value))
const server = computed(() => device.value?.Role === 'D')
const records = computed(() => (device.value?.Activity || []).filter((r) =>
  [r.Project, projectName(r.Project), r.Operation, r.Result].some((value) =>
    value.toLowerCase().includes(logQuery.value.trim().toLowerCase()))))
function projectName(id: string) {
  return device.value?.Projects.find((p) => p.Card.Id === id)?.Name || id
}
async function refresh() {
  device.value = await host().Device()
  if (!project.value) selected.value = projects.value[0]?.Card.Id || ''
  generation.value++
}
let activeStatus = ''
async function loadStatus() {
  if (activeStatus) void host().CancelRead(activeStatus)
  const id = project.value?.Card.Id
  status.value = undefined
  statusError.value = ''
  if (!id) return
  const request = activeStatus = crypto.randomUUID()
  try {
    const result = await host().RepoStatus(request, id)
    if (activeStatus !== request) return
    status.value = result
    if (!result.Branches.includes(branch.value)) {
      branch.value = result.Branches.includes(result.Branch) ? result.Branch : (result.Branches[0] || '')
    }
  } catch (err) {
    if (activeStatus === request) statusError.value = errorText(err)
  } finally {
    if (activeStatus === request) activeStatus = ''
  }
}
watch([selected, generation], loadStatus)
function select(p: Project, b = '') {
  if (p.Card.Id !== selected.value) {
    status.value = undefined
    selected.value = p.Card.Id
  }
  branch.value = b || (p.Card.Id === selected.value ? status.value?.Branch || status.value?.Branches[0] || '' : '')
  page.value = 0
}
function go(i: number) {
  page.value = i
  if (i === 2) void host().Device().then((value) => { device.value = value }).catch((err) => { notice.value = errorText(err) })
}
function open(action: string) { notice.value = ''; modal.value = action }
function close() { modal.value = '' }
async function afterChange() {
  try { await refresh() } catch (err) { notice.value = errorText(err) }
}
function setTitle(label: string) {
  const runtime = (window as Window & { runtime?: { WindowSetTitle(title: string): void } }).runtime
  runtime?.WindowSetTitle('GitBridge V5 · P2 · ' + label)
}
watch(() => device.value?.Role, (role) => {
  if (role !== undefined) setTitle(role === 'D' ? '服务端' : role === 'L' ? '客户端' : '设备设置')
})
onMounted(async () => {
  try {
    await refresh()
    if (project.value) page.value = 0
  } catch (err) { startupError.value = errorText(err); setTitle('设备未就绪') }
})
</script>

<template>
  <header id="topbar">
    <button aria-label="切换侧栏" @click="prefs['work.fold'] = !prefs['work.fold']">☰</button>
    <div class="bar brand"><Icon name="branch" :size="29" /><strong>GitBridge</strong></div>
    <nav>
      <button v-for="(tab, i) in tabs" :key="tab" :disabled="!device" :class="{ active: page === i }" @click="go(i)">
        <Icon :name="['repo', 'box', 'time', 'pc'][i]" />{{ tab }}
      </button>
    </nav>
    <button class="push" @click="reset('work')">恢复默认布局</button>
    <span class="role"><Icon name="pc" />{{ device?.Role ? server ? '服务端' : '客户端' : '设备设置' }}</span>
  </header>
  <section :class="{ railClosed: prefs['work.fold'] }" :style="{ '--sidebar': px('work.sidebar'), '--lower': px('work.lower'), '--summary': px('work.summary') }">
    <aside id="side">
      <div class="bar">
        <button class="groupToggle" :aria-expanded="!prefs['work.projects']" @click="prefs['work.projects'] = !prefs['work.projects']">⌄ 项目 · {{ projects.length }}</button>
        <button class="push" :disabled="!device?.Role" @click="open(server ? 'add' : 'card')"><Icon name="plus" />添加</button>
      </div>
      <div v-show="!prefs['work.projects']" class="projects" :style="{ height: px('work.groups') }">
        <button v-for="p in projects" :key="p.Card.Id" :class="{ active: p.Card.Id === selected }" @click="select(p)"><Icon name="repo" />{{ p.Name }}</button>
      </div>
      <Split v-show="!prefs['work.projects']" field="work.groups" label="调整项目和分支高度" vertical />
      <div class="bar"><button class="groupToggle" :aria-expanded="!prefs['work.branches']" @click="prefs['work.branches'] = !prefs['work.branches']">⌄ {{ server ? '裸库' : '本地' }}分支</button></div>
      <div v-show="!prefs['work.branches']">
        <button v-for="b in status?.Branches" :key="b" :class="{ active: b === branch }" @click="project && select(project, b)">
          <Icon name="branch" />{{ b }}<em class="push" v-if="b === status?.Branch">当前</em>
        </button>
      </div>
      <hr />
      <button :disabled="!project" @click="open('project')"><Icon name="link" />项目设置</button>
    </aside>
    <Split field="work.sidebar" label="调整侧栏宽度" />
    <main id="work">
      <article v-if="startupError"><h2>设备未就绪</h2><p role="alert">{{ startupError }}</p></article>
      <article v-else-if="!device">正在打开本机数据…</article>
      <template v-else-if="page === 0">
        <Workspace v-if="project" :key="project.Card.Id + '/' + branch + '/' + generation" :project="project" :server="server" :branch="branch" :status="status" :status-error="statusError" @checkout="open('checkout')" @bind="open('bind')" @refresh="generation++" />
        <article v-else><h2>工作区</h2><p>暂无可浏览项目。</p><button @click="go(3)">设备与存储</button></article>
      </template>
      <article v-else-if="page === 1">
        <h2>交接包</h2>
        <div class="bar"><button disabled>导入交接包</button><button disabled>导出交接包</button></div>
        <p class="item">当前阶段可交换设备卡、项目授权和绑定历史凭据。代码交接将在后续阶段启用。</p>
        <button @click="go(3)">前往设备与存储</button>
      </article>
      <article v-else-if="page === 2">
        <div class="bar heading"><h2>操作记录</h2><input class="push" v-model="logQuery" type="search" placeholder="搜索项目、操作或结果" aria-label="搜索操作记录" /></div>
        <p v-if="!records.length" class="item">没有匹配的操作记录。</p>
        <div v-for="(r, i) in records" :key="i" class="item bar event">
          <b>{{ r.Operation }}</b><span>{{ projectName(r.Project) }}</span><span class="push">{{ r.Result }}</span><time>{{ r.Time }}</time>
        </div>
      </article>
      <Manager v-else :device="device" @changed="afterChange" @open="open" />
    </main>
  </section>
  <footer id="bridgeFooter">
    <span :class="{ green: device?.Peer }">{{ device?.Peer ? '●　设备已配对' : '○　未配对' }}</span>
    <span v-if="status">　{{ status.State }}</span>
    <span class="push" role="status">{{ notice || 'GitBridge V5 · P2' }}</span>
  </footer>
  <SettingsDialog v-if="modal && device" :action="modal" :project="project" :branch="branch" :server="server" @close="close" @changed="afterChange" />
</template>

