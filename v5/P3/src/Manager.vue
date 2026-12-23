<script setup lang="ts">
import { ref } from 'vue'
import { errorText, host, type Device } from './api'

defineProps<{device: Device}>()
const emit = defineEmits<{ changed: []; open: [action: string] }>()
const busy = ref(false), message = ref('')
async function perform(action: () => Promise<void>, complete: string) {
  if (busy.value) return
  busy.value = true
  message.value = ''
  try { await action(); message.value = complete; emit('changed') }
  catch (error) { message.value = errorText(error) }
  finally { busy.value = false }
}
</script>

<template>
  <article class="management">
    <h2>设备与存储</h2>
    <p v-if="message" class="item" role="status">{{ message }}</p>
    <template v-if="!device.Role">
      <h3>设置本机角色</h3>
      <p>此配置的角色和设备指纹会在初始化后固定。</p>
      <div class="bar">
        <button :disabled="busy" @click="perform(() => host().Initialize('D'), '服务端身份已创建')">初始化服务端</button>
        <button :disabled="busy" @click="perform(() => host().Initialize('L'), '客户端身份已创建')">初始化客户端</button>
      </div>
    </template>
    <template v-else>
      <h3>设备配对</h3>
      <dl class="item fingerprints">
        <dt>本机完整指纹</dt><dd><code>{{ device.Fingerprint }}</code></dd>
        <dt>对端完整指纹</dt><dd><code v-if="device.Peer">{{ device.Peer }}</code><span v-else>尚未配对</span></dd>
      </dl>
      <div class="bar">
        <button v-if="device.Role === 'D'" :disabled="!!device.Peer" @click="$emit('open', 'invite')">导出配对邀请</button>
        <button v-else :disabled="!device.Peer" @click="$emit('open', 'reply')">导出配对应答</button>
        <button @click="$emit('open', 'card')">{{ device.Role === 'D' ? '导入配对应答' : '导入邀请或项目授权' }}</button>
      </div>
      <h3>项目授权 · .gbpair</h3>
      <div class="bar item">
        <template v-if="device.Role === 'D'">
          <button @click="$emit('open', 'add')">添加本地测试裸库</button>
          <button :disabled="!device.Peer || !device.Projects.length" class="primary" @click="$emit('open', 'grant')">导出项目授权</button>
        </template>
        <button v-else :disabled="!device.Peer" @click="$emit('open', 'card')">导入项目授权</button>
        <span class="push">{{ device.Projects.length }} 个项目</span>
      </div>
      <div v-for="project in device.Projects.filter((p) => p.Disabled)" :key="project.Card.Id" class="bar item">
        <span>{{ project.Name }} · 已从本机工作区移除</span>
        <button class="push" :disabled="busy" @click="perform(() => host().SetProjectActive(project.Card.Id, true), '项目已恢复')">恢复项目</button>
      </div>
    </template>
    <h3>本机数据根</h3>
    <div class="bar item"><code class="wrap">{{ device.Root }}</code><button v-if="device.Role === 'L'" class="push" :disabled="busy" @click="perform(() => host().ReconcileCheckout(), '检出意图已核实，无待处理项')">核实上次检出</button></div>
  </article>
</template>

