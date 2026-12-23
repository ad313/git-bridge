import { sampleDiff } from './sample'
import type { Project, Commit } from './model'
const titles = [
  [
    '修复重复退款导致的订单状态异常',
    '补充退款接口幂等校验',
    '合并支付回调分支到 develop',
    '优化订单列表分页查询',
    '处理支付回调超时重试',
    '统一订单状态枚举',
    '更新订单模块集成测试',
    '调整数据库连接池配置',
    '初始化订单服务',
  ],
  [
    '调整搜索面板布局',
    '修复筛选条件重置',
    '优化表格渲染',
    '更新路由配置',
    '初始化控制台',
  ],
  ['优化缓存过期策略', '新增缓存读写测试', '更新 SDK 文档', '初始化工具库'],
]
export const projects: Project[] = [
  'order-service',
  'web-console',
  'shared-sdk',
].map((name, p) => {
  const branches = [
    'develop',
    'main',
    'feature/' + ['refund', 'search', 'cache'][p],
    'release/2.4',
  ]
  const f = ['Order', 'Console', 'Cache'][p],
    dir = 'src/modules/' + ['orders', 'console', 'cache'][p] + '/'
  const groups = [
    [
      'M src/' + f + 'Service.ts',
      'M src/' + f + 'Types.ts',
      'A tests/' + f + '.spec.ts',
    ],
    [
      'M ' + dir + 'api/validate.ts',
      'A tests/' + f.toLowerCase() + '/validation.spec.ts',
    ],
    ['A tests/' + f.toLowerCase() + '/feature.spec.ts'],
    ['M package.json', 'M docs/releases/2.4.md', 'D scripts/release-old.js'],
  ]
  const incoming = [
    [
      'M ' + dir + 'api/validate.ts',
      'M ' + dir + 'services/orders.ts',
      'M ' + dir + 'models/status.ts',
      'A tests/regression.spec.ts',
    ],
    ['M ' + dir + 'api/validate.ts', 'A tests/validation.spec.ts'],
    [
      'M ' + dir + 'index.ts',
      'D ' + dir + 'legacy/adapter.ts',
      'M docs/usage.md',
    ],
  ]
  return {
    name,
    branches,
    current: branches[p === 1 ? 1 : 0],
    rows(branch, remote = false, outgoing = false): Commit[] {
      const b = branches.indexOf(branch)
      const labels = remote
        ? [
            '修复订单导出时的金额精度',
            '校验批量导出的日期范围',
            '移除旧版订单导出适配器',
          ]
        : b === 1
          ? titles[p].slice(-3)
          : b
            ? [
                b === 2 ? '新增功能测试' : '准备发布 2.4',
                ...titles[p].slice(-3),
              ]
            : titles[p]
      return labels.map((t, i) => {
        const files = remote ? incoming[i] : [...groups[(i + b) % 4]]
        if (outgoing && !i && !b) files.unshift(groups[1][0])
        return {
          t,
          branch,
          id: (
            (remote ? 0xac982be : 0x8f3ac21) +
            p * 98117 +
            b * 1234 +
            i * 1734191
          ).toString(16),
          author: ['林辰', '陈远', '许宁'][i % 3],
          date:
            '12-' +
            (22 - Math.floor(i / 3)) +
            ' ' +
            ['15:42', '13:06', '09:28'][i % 3],
          files: files.map((v) => ({
            path: v.slice(2),
            branch,
            status: v[0],
            count: 1,
            lines: sampleDiff(v, name),
          })),
        }
      })
    },
  }
})
