<script setup lang="ts">
import { computed, onMounted, ref } from 'vue'
import { cardLabels, errorText, host, type BindPlan, type CardView, type Checkout, type Project, type Selection } from './api'
import { notice } from './session'

const props = defineProps<{action: string; project?: Project; branch: string; server: boolean}>()
const emit = defineEmits<{close: []; changed: []}>()
const panel = ref<HTMLDialogElement>(), selected = ref<Selection>(), card = ref<CardView>(), bind = ref<BindPlan>(), checkout = ref<Checkout>()
const name = ref(props.action === 'project' ? props.project?.Name || '' : '')
const branches = ref(''), mappings = ref(''), verified = ref(''), message = ref(''), busy = ref(false), remove = ref(false)
const id = computed(() => props.project?.Card.Id || '')
const saving = computed(() => ['invite', 'reply', 'grant'].includes(props.action))
const title = computed(() => saving.value ? '导出' + cardLabels[props.action] : ({
  add: '添加本地测试裸库', card: '导入 .gbpair 文件', project: '项目设置',
  bind: '绑定客户端工作目录', checkout: '确认切换到此分支',
}[props.action] || 'GitBridge'))
async function perform(task: () => Promise<void>) {
  if (busy.value) return
  busy.value = true
  message.value = ''
  try { await task() }
  catch (err) { message.value = errorText(err) }
  finally { busy.value = false }
}
async function close() {
  if (busy.value) return
  await perform(async () => { await host().DiscardPlans(); panel.value?.close(); emit('close') })
}
async function finish(text: string) {
  notice.value = text
  await host().DiscardPlans()
  emit('changed')
  panel.value?.close()
  emit('close')
}
async function chooseDirectory() {
  const value = await host().Choose('directory')
  if (!value.Token) return
  selected.value = value
  bind.value = undefined
  if (props.action === 'bind') bind.value = await host().PrepareBind(id.value, value.Token)
}
async function chooseCard() {
  const value = await host().Choose('card')
  if (!value.Token) return
  selected.value = value
  card.value = undefined
  verified.value = ''
  card.value = await host().InspectCard(value.Token)
}
async function exportCard() {
  const value = await host().Choose('saveCard')
  if (!value.Token) return
  await host().ExportCard(value.Token, props.action)
  await finish(cardLabels[props.action] + '文件已生成')
}
async function basis(out: boolean) {
  const value = await host().Choose(out ? 'saveBasis' : 'basis')
  if (!value.Token) return
  if (out) await host().ExportBasis(id.value, value.Token)
  else await host().ImportBasis(id.value, value.Token)
  await finish(out ? '绑定历史凭据已生成' : '历史凭据已核对，可以绑定已有仓库')
}
async function add() {
  if (!selected.value) return
  const allowed = branches.value.split(',').map((v) => v.trim()).filter(Boolean)
  const routes = mappings.value.split(',').map((v) => v.trim()).filter(Boolean).map((pair) => {
    const values = pair.split('>').map((v) => v.trim())
    if (values.length > 2 || values.some((v) => !v)) throw new Error('映射格式应为 source > target，或填写同名分支。')
    return { Source: values[0]!, Target: values.at(-1)! }
  })
  await host().AddProject(name.value, selected.value.Token, allowed, routes)
  await finish('本地测试裸库已添加')
}
onMounted(() => {
  panel.value?.showModal()
  if (props.action === 'checkout') void perform(async () => { checkout.value = await host().PrepareCheckout(id.value, props.branch) })
})
</script>

<template>
  <dialog ref="panel" class="settings" @cancel.prevent="close">
    <h3>{{ title }}</h3>
    <p v-if="message" class="item" role="alert">{{ message }}</p>
    <template v-if="saving">
      <p v-if="action === 'grant'">授权按已登记顺序签发。客户端可导入项目并绑定自己的目录。</p>
      <p v-else>将文件交给对端，并通过可信渠道核对本机完整指纹。</p>
      <button :disabled="busy" class="primary" @click="perform(exportCard)">选择保存位置</button>
    </template>
    <template v-else-if="action === 'card'">
      <button :disabled="busy" @click="perform(chooseCard)">选择 .gbpair 文件</button>
      <div v-if="card" class="fields">
        <b>{{ cardLabels[card.Kind] }}</b>
        <span v-if="card.Projects.length">授权项目　{{ card.Projects.map((p) => p.Name).join('、') }}</span>
        <span>文件中的对端完整指纹</span><code data-fingerprint>{{ card.Fingerprint }}</code>
        <label>从可信渠道获取并输入对端完整指纹<input v-model.trim="verified" maxlength="64" spellcheck="false" autocomplete="off" /></label>
        <button class="primary" :disabled="busy || verified.length !== 64" @click="perform(async () => {
          await host().ImportCard(selected!.Token, verified, card!.Kind)
          await finish(cardLabels[card!.Kind] + '已导入')
        })">确认导入</button>
      </div>
    </template>
    <template v-else-if="action === 'add'">
      <div class="fields">
        <label>项目名称<input v-model="name" maxlength="20" placeholder="例如 orders" /></label>
        <button :disabled="busy" @click="perform(chooseDirectory)">选择裸库目录</button>
        <code v-if="selected">{{ selected.Name }}</code>
        <label>允许分支，逗号分隔<input v-model="branches" placeholder="develop, review" /></label>
        <label>可回交映射，逗号分隔<input v-model="mappings" placeholder="例如 review > review，留空为只读" /></label>
      </div>
      <button class="primary" :disabled="busy || !name.trim() || !selected || !branches.trim()" @click="perform(add)">确认添加</button>
    </template>
    <template v-else-if="action === 'project' && project">
      <div class="fields">
        <label>本机显示名称<input v-model="name" maxlength="20" /></label>
        <span>项目 ID　<code>{{ project.Card.Id }}</code></span>
        <span>授权名称　{{ project.Card.Name }} · 规则版本 {{ project.Card.Rule.Revision }}</span>
        <span>目录　<code>{{ project.Binding.Path || '未绑定' }}</code></span>
        <span>允许分支　{{ project.Card.Rule.Branches.join('、') }}</span>
        <span>回交映射　{{ project.Card.Rule.Writes?.map((r) => r.Source + ' → ' + r.Target).join('、') || '只读' }}</span>
        <span v-if="project.Roots">已导入服务端绑定历史凭据</span>
      </div>
      <div class="bar">
        <button :disabled="busy || name.trim() === project.Name" @click="perform(async () => { await host().Rename(id, name); await finish('本机显示名称已更新') })">保存名称</button>
        <button v-if="server" :disabled="busy" @click="perform(() => basis(true))">导出绑定历史凭据</button>
        <button v-else-if="!project.Binding.Path" :disabled="busy" @click="perform(() => basis(false))">导入绑定历史凭据</button>
        <button :disabled="busy" @click="remove = !remove">移除本机项目</button>
      </div>
      <p v-if="remove">从本机工作区隐藏项目，保留仓库、授权、绑定和操作记录。可以从设备页恢复。</p>
      <button v-if="remove" :disabled="busy" @click="perform(async () => { await host().SetProjectActive(id, false); await finish('项目已从本机工作区移除') })">确认移除</button>
    </template>
    <template v-else-if="action === 'bind'">
      <p>选择已有仓库前，请在项目设置中导入服务端绑定历史凭据。也可选择已存在的空目录。</p>
      <button :disabled="busy" @click="perform(chooseDirectory)">选择工作目录</button>
      <div v-if="bind" class="fields">
        <code>{{ bind.Binding.Path }}</code><span v-if="bind.Branch">{{ bind.Branch }}　<code>{{ bind.Head }}</code></span>
        <p>{{ bind.LocalHistory }}</p>
        <button class="primary" :disabled="busy" @click="perform(async () => { await host().ConfirmBind(bind!.Token); await finish('工作目录已绑定') })">确认绑定</button>
      </div>
    </template>
    <template v-else-if="action === 'checkout' && checkout">
      <div class="fields">
        <span>当前分支　{{ checkout.From }}</span><code>{{ checkout.Before }}</code>
        <span>目标分支　{{ checkout.To }}</span><code>{{ checkout.After }}</code>
      </div>
      <button class="primary" :disabled="busy || !!message" @click="perform(async () => { await host().ConfirmCheckout(checkout!.Token); await finish('已核实切换到 ' + checkout!.To) })">确认切换</button>
      <p v-if="message" class="muted">关闭窗口并刷新仓库后，可以重新检查切换条件。</p>
    </template>
    <div class="bar"><span v-if="busy" role="status">正在处理…</span><button class="push" :disabled="busy" @click="close">关闭</button></div>
  </dialog>
</template>

