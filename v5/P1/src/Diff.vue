<script setup lang="ts">
import { computed, ref, onMounted, nextTick, watch } from 'vue'
import { stats, type FileRow } from './model'
import { prefs, reset, px } from './session'
import Split from './Split.vue'
const props = defineProps<{
  files: FileRow[]
  initial: number
  title: string
  source: string
  summary?: boolean
}>()
defineEmits(['close'])
const panel = ref<HTMLDialogElement>(),
  lines = ref<HTMLElement>(),
  index = ref(props.initial),
  pos = ref(0)
const file = computed(() => props.files[index.value])
const pairs = computed(() => {
  const nums = [0, 0]
  let group = -1,
    changed = false
  return file.value.lines.map((line) => {
    const change = Array.isArray(line)
    if (change && !changed) group++
    changed = change
    return {
      group: change ? group : -1,
      cells: (change ? line : [line, line]).map((text, k) => ({
        text,
        n: text === null ? 0 : ++nums[k],
      })),
    }
  })
})
const count = computed(() =>
  pairs.value.reduce((max, p) => Math.max(max, p.group + 1), 0),
)
function jump(i: number) {
  pos.value = i
  // Scroll after Vue has updated the highlighted group.
}
watch(pos, () =>
  nextTick(() =>
    lines.value?.querySelector('.target')?.scrollIntoView({ block: 'center' }),
  ),
)
watch(index, async () => {
  pos.value = 0
  await nextTick()
  lines.value!.scrollTop = 0
  panel.value?.querySelector('.selected')?.scrollIntoView({ block: 'nearest' })
})
onMounted(() => {
  panel.value!.showModal()
  panel.value!.querySelector('.selected')?.scrollIntoView({ block: 'nearest' })
})
</script>
<template>
  <Teleport to="body"
    ><dialog
      id="diff"
      aria-label="文件内容对比"
      ref="panel"
      :class="{ maximized: prefs['diff.max'], fold: prefs['diff.fold'] }"
      :style="{ '--rail': px('diff.rail') }"
      @close="$emit('close')"
    >
      <div class="diffTitle">
        <div>
          <h3 :title="file.path">{{ file.path }}</h3>
          <small
            >{{ title }} · {{ file.branch
            }}{{ summary ? ' · ' + file.count + ' 次' : '' }}</small
          >
        </div>
        <button @click="reset('diff')">恢复默认布局</button
        ><button @click="prefs['diff.fold'] = !prefs['diff.fold']">
          {{ prefs['diff.fold'] ? '展开' : '收起' }}文件栏</button
        ><button @click="prefs['diff.max'] = !prefs['diff.max']">
          {{ prefs['diff.max'] ? '还原' : '最大化' }}</button
        ><button @click="panel?.close()">返回{{ source }}</button>
      </div>
      <div class="diffBody">
        <div class="fileRail">
          <div class="bar">
            <b>变更文件</b><small class="push">{{ files.length }} 个文件</small>
          </div>
          <div class="fileRows">
            <button
              v-for="(f, i) in files"
              :key="i"
              :class="{ selected: index === i }"
              @click="index = i"
            >
              <i class="blue">{{ f.status }}</i
              ><span
                >{{ f.path.split('/').pop()
                }}<small
                  >{{ f.branch }} ·
                  {{ f.path.substring(0, f.path.lastIndexOf('/')) }}</small
                ></span
              >
            </button>
          </div>
        </div>
        <Split field="diff.rail" label="调整文件栏宽度" />
        <div class="diffCode">
          <div class="sides">
            <div class="bar" v-for="k in [0, 1]" :key="k">
              <b>{{ summary ? '交接' : '修改' }}{{ k ? '后' : '前' }}</b
              ><small>{{
                k
                  ? file.status === 'D'
                    ? '文件已删除'
                    : '最终版本'
                  : file.status === 'A'
                    ? '文件不存在'
                    : summary
                      ? '基准版本'
                      : '父提交'
              }}</small
              ><b class="push" :class="k ? 'green' : 'red'"
                >{{ k ? '+' : '−' }} {{ stats(file)[1 - k] }}</b
              >
            </div>
          </div>
          <div id="lines" ref="lines">
            <div
              class="pair"
              v-for="(row, i) in pairs"
              :key="i"
              :class="{ target: row.group === pos }"
            >
              <div
                v-for="(cell, k) in row.cells"
                :key="k"
                :class="
                  !cell.n ? 'blank' : row.group < 0 ? '' : k ? 'plus' : 'minus'
                "
              >
                <template v-if="cell.n"
                  ><i>{{ cell.n }}</i
                  ><b>{{ row.group < 0 ? '' : k ? '+' : '−' }}</b
                  ><span>{{ cell.text }}</span></template
                >
              </div>
            </div>
          </div>
        </div>
      </div>
      <div class="bar tools">
        <button :disabled="!pos" @click="jump(pos - 1)">↑ 上一个差异</button
        ><small>{{ count ? pos + 1 : 0 }} / {{ count }}</small
        ><button :disabled="pos + 1 >= count" @click="jump(pos + 1)">
          ↓ 下一个差异</button
        ><small class="push">文件 {{ index + 1 }} / {{ files.length }}</small
        ><button :disabled="!index" @click="index--">上一个文件</button
        ><button :disabled="index + 1 >= files.length" @click="index++">
          下一个文件
        </button>
      </div>
      <button class="windowClose" aria-label="关闭对比" @click="panel?.close()">
        ×
      </button>
    </dialog></Teleport
  >
</template>
