<script setup lang="ts">
import Icon from './Icon.vue'
defineProps<{ desk: boolean; current: string; pending: number }>()
defineEmits(['open'])
</script>
<template>
  <div class="bar sync">
    <Icon name="link" :size="21" /><b>客户端 → 服务端</b
    ><span>{{ current }}</span
    ><span>{{ desk ? '等待导入客户端回交包' : pending + ' 条提交待交接' }}</span
    ><small class="push" v-if="!desk">上次快照　12-22 09:28</small
    ><button :class="{ push: desk }" @click="$emit('open')">
      {{ desk ? '查看回交' : '检查更新' }}
    </button>
  </div>
</template>
