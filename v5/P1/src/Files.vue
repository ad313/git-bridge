<script setup lang="ts">
import { computed, ref } from 'vue'
import { stats, type FileRow } from './model'
import Diff from './Diff.vue'
const props = defineProps<{
  files: FileRow[]
  title: string
  source: string
  summary?: boolean
  work?: boolean
  multi?: boolean
}>()
const index = ref(-1)
const counts = computed(() => props.files.map(stats))
const total = (k: number) => counts.value.reduce((a, b) => a + b[k], 0)
</script>
<template>
  <div :id="work ? undefined : 'paths'">
    <b>{{ summary ? '全部变更文件' : '变更文件' }} · {{ files.length }}</b
    >　　 <span class="green">+{{ total(0) }}</span
    >　<span class="red">−{{ total(1) }}</span>
    <small v-if="!work"
      >点击文件查看{{ summary ? '交接前后' : '修改前后' }}差异</small
    >
    <button
      v-for="(f, i) in files"
      :key="f.branch + ':' + f.path"
      :class="work ? 'workFile' : 'path'"
      @click="index = i"
    >
      <b
        :class="f.status === 'A' ? 'green' : f.status === 'D' ? 'red' : 'blue'"
        >{{ f.status }}</b
      >
      <code>{{ multi ? f.branch + ' · ' : '' }}{{ f.path }}</code
      ><small v-if="summary" class="push">{{ f.count }} 次</small
      ><span class="push green">+{{ counts[i][0] }}</span
      ><span class="red">−{{ counts[i][1] }}</span
      ><span class="blue">对比 ›</span>
    </button>
    <Diff
      v-if="index >= 0"
      :initial="index"
      :files="files"
      :title="title"
      :summary="summary"
      :source="source"
      @close="index = -1"
    />
  </div>
</template>
