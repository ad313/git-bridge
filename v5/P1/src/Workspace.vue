<script setup lang="ts">
import { computed, ref, watch } from 'vue'
import type { Project } from './model'
import Split from './Split.vue'
import Sync from './Sync.vue'
import Icon from './Icon.vue'
import Files from './Files.vue'
const props = defineProps<{ project: Project; desk: boolean; branch: string }>()
defineEmits(['open', 'info'])
const q = ref(''),
  selection = ref(0)
const rows = computed(() => props.project.rows(props.branch))
const matches = computed(() =>
  rows.value
    .map((v, i) => ({ ...v, i }))
    .filter((v) =>
      [v.t, v.author, v.id]
        .join(' ')
        .toLowerCase()
        .includes(q.value.toLowerCase()),
    ),
)
const selected = computed(
  () => matches.value.find((r) => r.i === selection.value) ?? matches.value[0],
)
const pending = computed(() => (props.project.current === 'develop' ? 2 : 0))
watch(
  () => [props.project, props.branch],
  () => {
    q.value = ''
    selection.value = 0
  },
)
</script>
<template>
  <article>
    <div class="bar">
      <div>
        <h2>{{ project.name }}</h2>
        <p class="muted">
          {{
            desk
              ? '本地裸库　D:/repos/' + project.name + '.git'
              : '工作目录　D:/work/' +
                project.name +
                '　·　已检出 ' +
                project.current
          }}
        </p>
      </div>
      <button class="push" @click="$emit('open', false)">
        <Icon name="down" />导入交接包</button
      ><button class="primary" @click="$emit('open', true)">
        <Icon name="up" />导出交接包
      </button>
    </div>
    <Sync
      :desk="desk"
      :current="project.current"
      :pending="pending"
      @open="$emit('open', false)"
    />
    <div class="bar search">
      <h3>提交记录</h3>
      <Icon name="branch" /><b class="blue">{{ branch }}</b
      ><template v-if="!desk"
        ><em v-if="branch === project.current">已检出</em
        ><button v-else @click="$emit('info', '切换到此分支')">
          切换到此分支
        </button></template
      ><input
        type="search"
        class="push"
        placeholder="搜索提交说明、作者或 ID"
        v-model="q"
      />
    </div>
  </article>
  <div class="history">
    <div class="row head">
      <span>分支图</span><span>提交说明</span><span>提交 ID</span
      ><span>作者</span><span>时间</span>
    </div>
    <div
      v-for="(r, j) in matches"
      :key="r.id"
      class="row"
      tabindex="0"
      :class="{ selected: r.i === selected.i }"
      @click="selection = r.i"
      @keydown.enter="selection = r.i"
    >
      <svg width="46" height="42" style="overflow: visible">
        <path
          stroke="#4787eb"
          stroke-width="2"
          :d="
            'M12 ' + (j ? -1 : 21) + 'V' + (j === matches.length - 1 ? 21 : 44)
          "
        />
        <path
          v-if="!q && matches.length > 5 && j >= 2 && j <= 5"
          stroke="#13a68c"
          fill="none"
          stroke-width="2"
          :d="
            j === 2
              ? 'M12 21 Q34 21 34 44'
              : j === 5
                ? 'M34 -1 Q34 21 12 21'
                : 'M34 -1V44'
          "
        />
        <circle
          :cx="j === 4 && !q ? 34 : 12"
          cy="21"
          r="5"
          fill="#286aea"
          stroke="white"
        />
      </svg>
      <span
        >{{ r.t }}　<em
          class="tag"
          v-if="!desk && branch === project.current && r.i < pending"
          >待交接</em
        ></span
      ><code>{{ r.id }}</code
      ><span>{{ r.author }}</span
      ><small>{{ r.date }}</small>
    </div>
  </div>
  <Split field="work.lower" label="调整提交详情高度" vertical reverse />
  <div id="info">
    <div v-if="selected" class="detail">
      <div>
        <div class="bar">
          <b>提交详情</b><code>{{ selected.id }}</code>
        </div>
        <p>
          <b>{{ selected.t }}</b>
        </p>
        <p class="muted">{{ selected.author }}　·　2026-{{ selected.date }}</p>
        <p class="muted">父提交　{{ rows[selected.i + 1]?.id || '无' }}</p>
      </div>
      <Split field="work.summary" label="调整提交详情和变更文件宽度" /><Files
        work
        source="工作区"
        :title="project.name + ' · ' + selected.id + ' ' + selected.t"
        :files="selected.files"
      />
    </div>
    <article v-else>没有匹配的提交，请调整搜索条件。</article>
  </div>
</template>
