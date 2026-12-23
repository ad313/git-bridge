<script setup lang="ts">
import { onBeforeUnmount, ref, watch } from 'vue'
import { errorText, host, type Commit, type Detail, type Project, type Status } from './api'
import Viewer from './Viewer.vue'
import Split from './Split.vue'
import Icon from './Icon.vue'

const props = defineProps<{project: Project; server: boolean; branch: string; status?: Status; statusError: string}>()
defineEmits<{ checkout: []; bind: []; refresh: [] }>()
const query = ref(''), rows = ref<Commit[]>([]), detail = ref<Detail>(), selected = ref('')
const loading = ref(false), detailLoading = ref(false), error = ref(''), detailError = ref('')
const next = ref(0), tip = ref('')
let listRequest = '', detailRequest = ''
let timer: ReturnType<typeof setTimeout> | undefined
function stopDetail() {
  if (detailRequest) void host().CancelRead(detailRequest)
  detailRequest = ''
  detail.value = undefined
  detailError.value = ''
  detailLoading.value = false
}
function stopList() {
  clearTimeout(timer)
  if (listRequest) void host().CancelRead(listRequest)
  listRequest = ''
  loading.value = false
}
async function loadDetail(id: string) {
  stopDetail()
  selected.value = id
  const request = detailRequest = crypto.randomUUID()
  detailLoading.value = true
  try {
    const result = await host().Detail(request, props.project.Card.Id, props.branch, id)
    if (request === detailRequest) detail.value = result
  } catch (err) {
    if (request === detailRequest) detailError.value = errorText(err)
  } finally {
    if (request === detailRequest) { detailRequest = ''; detailLoading.value = false }
  }
}
async function load(offset: number) {
  stopList()
  if (!props.branch) return
  error.value = ''
  const request = listRequest = crypto.randomUUID()
  loading.value = true
  try {
    const result = await host().Commits(request, props.project.Card.Id, props.branch, query.value, tip.value, offset)
    if (request !== listRequest) return
    rows.value = offset ? [...rows.value, ...result.Rows] : result.Rows
    tip.value = result.Tip
    next.value = result.Next
    if (!offset && result.Rows[0]) void loadDetail(result.Rows[0].ID)
  } catch (err) {
    if (request === listRequest) error.value = errorText(err)
  } finally {
    if (request === listRequest) { listRequest = ''; loading.value = false }
  }
}
watch(query, () => {
  stopList(); stopDetail()
  rows.value = []; selected.value = ''; next.value = 0; error.value = ''
  loading.value = true
  timer = setTimeout(() => void load(0), 180)
})
watch(() => props.branch, () => void load(0), { immediate: true })
onBeforeUnmount(() => { stopList(); stopDetail() })
const viewer=ref(''),initial=ref('')
</script>

<template>
  <article>
    <div class="bar">
      <div>
        <h2>{{ project.Name }}</h2>
        <p class="muted scope-path">{{ server ? '本地裸库' : '工作目录' }}　{{ project.Binding.Path || '未绑定' }}</p>
      </div>
      <button class="push" @click="$emit('refresh')">刷新仓库</button>
      <button v-if="!server && !project.Binding.Path" class="primary" @click="$emit('bind')">绑定工作目录</button>
    </div>
    <p v-if="statusError" class="item workspace-error" role="alert">{{ statusError }}</p>
    <div v-else class="bar item">
      <b>{{ status?.State || '正在核对仓库…' }}</b>
      <span v-if="status?.Branch">已检出 {{ status.Branch }}</span>
      <code v-if="status?.Head" class="wrap">{{ status.Head }}</code>
    </div>
    <div class="bar search">
      <h3>提交记录</h3><Icon v-if="branch" name="branch" /><b class="blue">{{ branch }}</b>
      <em v-if="branch && branch === status?.Branch">已检出</em>
      <button v-else-if="branch && !server" @click="$emit('checkout')">切换到此分支</button>
      <input class="push" type="search" aria-label="搜索提交" placeholder="搜索提交说明、作者或 ID" :disabled="!branch" v-model="query" />
    </div>
  </article>
  <div class="history">
    <div class="row head"><span>分支</span><span>提交说明</span><span>提交 ID</span><span>作者</span><span>时间</span></div>
    <div v-for="commit in rows" :key="commit.ID" class="row" role="button" tabindex="0" :class="{ selected: selected === commit.ID }" @click="loadDetail(commit.ID)" @keydown.enter="loadDetail(commit.ID)">
      <Icon name="branch" /><span>{{ commit.Subject }}</span><code :title="commit.ID">{{ commit.ID.slice(0, 12) }}</code><span>{{ commit.Author }}</span><small>{{ commit.Date }}</small>
    </div>
    <p v-if="error" role="alert" class="workspace-error">{{ error }}</p>
    <p v-else-if="!loading && !rows.length" class="page-actions">{{ branch ? '没有匹配的提交。' : '当前没有可浏览的本地授权分支。' }}</p>
    <div class="bar page-actions" v-if="loading || next">
      <span v-if="loading" role="status">正在读取提交…</span>
      <button v-if="next" :disabled="loading" @click="load(next)">加载更多</button>
    </div>
  </div>
  <Split field="work.lower" label="调整提交详情高度" vertical reverse />
  <div id="info">
    <div v-if="detail" class="detail">
      <div class="commit-detail">
        <b>提交详情</b>
        <p><code>{{ detail.Commit.ID }}</code></p>
        <p class="muted">{{ detail.Commit.Author }} · {{ detail.Commit.Date }}</p>
        <p class="muted">父提交　{{ detail.Commit.Parents?.join('　') || '无' }}</p>
        <pre>{{ detail.Message }}</pre>
      </div>
      <Split field="work.summary" label="调整提交详情和变更文件宽度" />
      <div class="changed-list">
        <div class="bar"><b>变更文件 · {{ detail.Files.length }}</b><button class="push" @click="initial=String();viewer=detail.Commit.ID">范围对比</button></div>
        <p v-if="(detail.Commit.Parents?.length ?? 0) > 1" class="muted">按第一父提交统计</p>
        <div v-for="file in detail.Files" :key="file.Path" class="item" role="button" tabindex="0" @keydown.enter="initial=file.Path;viewer=selected" @click="initial=file.Path;viewer=selected" style="cursor:pointer"><b>{{ file.Status }}</b><code>{{ file.Path }}</code><span>{{ file.Added === '-' ? '二进制' : '+' + file.Added + ' / −' + file.Deleted }}</span></div>
      </div>
    </div>
    <article v-else-if="detailLoading" role="status">正在读取提交详情…</article>
    <article v-else-if="detailError" role="alert">{{ detailError }}</article>
    <article v-else>请选择提交查看详情。</article>
  </div>
<Viewer v-if="viewer" :project="project" :branch="branch" :tip="viewer" :initial="initial" :history="rows" @close="viewer=String()" />
</template>


