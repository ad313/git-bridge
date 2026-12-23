<script setup lang="ts">
import { onMounted, ref } from 'vue'
import { progress, run, cancel, notice } from './session'
defineProps<{ title: string; text: string }>()
const emit = defineEmits(['close', 'ok'])
const panel = ref<HTMLDialogElement>()
onMounted(() => panel.value!.showModal())
function close() {
  cancel()
  panel.value!.close()
  emit('close')
}
function confirm() {
  run('confirm', () => {
    panel.value!.close()
    emit('ok')
  })
}
</script>
<template>
  <dialog ref="panel" @cancel.prevent="close">
    <h3>{{ title }}</h3>
    <p>{{ text }}</p>
    <p v-if="notice" role="alert">{{ notice }}</p>
    <div class="bar">
      <button class="push" @click="close">取消</button
      ><button class="primary" :disabled="!!progress" @click="confirm">
        {{ progress || '确认' }}
      </button>
    </div>
  </dialog>
</template>
