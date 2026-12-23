import type { Lines } from './model'
export function sampleDiff(file: string, project: string): Lines {
  const path = file.slice(2),
    name = path.split('/').pop()!.split('.')[0]
  if (file[0] === 'A')
    return [
      'import { describe, expect, it } from "vitest";',
      'import { validate } from "../src/api/validate";',
      '',
      'describe("' + name + '", () => {',
      '  it("拒绝无效请求", () => {',
      '    expect(validate(null)).toBe(false);',
      '  });',
      '});',
    ].map((s) => [null, s])
  if (file[0] === 'D')
    return (
      path.endsWith('.js')
        ? [
            'const build = require("./build");',
            '',
            'build({ version: "2.3" });',
          ]
        : [
            'import { legacyExport } from "./export";',
            '',
            'export function adapt(rows: Row[]) {',
            '  return legacyExport(rows);',
            '}',
          ]
    ).map((s) => [s, null])
  if (path === 'package.json')
    return [
      '{',
      '  "name": "' + project + '",',
      ['  "version": "2.3.0"', '  "version": "2.4.0"'],
      '}',
    ]
  if (path.endsWith('.md'))
    return path.includes('releases')
      ? [
          '# 发布记录',
          '',
          [null, '## 2.4.0'],
          [null, '- 更新构建流程，移除旧版发布脚本。'],
          [null, ''],
          '## 2.3.0',
        ]
      : ['# 使用说明', '', ['请调用旧版导出接口。', '请统一调用 exportRows。']]
  if (path.endsWith('index.ts'))
    return [
      [
        'export { adapt } from "./legacy/adapter";',
        'export { exportRows } from "./export";',
      ],
      'export * from "./models/status";',
    ]
  if (path.includes('validate'))
    return [
      'export function validate(input: RequestData | null) {',
      [null, '  if (!input) return false;'],
      [null, '  if (input.start > input.end) return false;'],
      ['  return true;', '  return Boolean(input.id);'],
      '}',
    ]
  if (/Types|status/.test(path))
    return [
      'export type Status =',
      '  | "pending"',
      ['  | "paid";', '  | "paid"'],
      [null, '  | "refunded";'],
      '',
      'export interface Result {',
      '  status: Status;',
      '}',
    ]
  if (name === 'orders')
    return [
      'import type { Order } from "../models/order";',
      '',
      'export function exportRows(orders: Order[]) {',
      '  return orders.map(order => ({',
      '    id: order.id,',
      [
        '    amount: order.amount / 100,',
        '    amount: (order.amount / 100).toFixed(2),',
      ],
      [null, '    currency: order.currency,'],
      '    status: order.status',
      '  }));',
      '}',
    ].concat(extraRows(true))
  if (name !== 'OrderService')
    return [
      'export function normalize(value: string) {',
      ['  return value;', '  return value.trim();'],
      '}',
    ]
  return [
    'import type { Order } from "./OrderTypes";',
    'import { saveOrder } from "./repository";',
    '',
    'export async function refund(order: Order) {',
    ['  await saveOrder(order);', null],
    [null, '  if (order.status === "refunded") {'],
    [null, '    return order;'],
    [null, '  }'],
    [null, ''],
    '  order.status = "refunded";',
    ['  return order;', '  return saveOrder(order);'],
    '}',
  ].concat(extraRows(false))
}
function extraRows(isExport: boolean): Lines {
  return [
    '',
    'export function groupByStatus(orders: Order[]) {',
    '  const groups = new Map<string, Order[]>();',
    '  for (const order of orders) {',
    '    const rows = groups.get(order.status) ?? [];',
    '    rows.push(order);',
    '    groups.set(order.status, rows);',
    '  }',
    '  return groups;',
    '}',
    '',
    'export function getTotal(orders: Order[]) {',
    '  return orders.reduce(',
    '    (sum, row) => sum + row.amount,',
    '    0',
    '  );',
    '}',
    '',
    'export function findOrder(orders: Order[], id: string) {',
    '  return orders.find(row => row.id === id);',
    '}',
    '',
    'export function getSummary(orders: Order[]) {',
    '  const groups = groupByStatus(orders);',
    '  const paid = groups.get("paid") ?? [];',
    '  const refunded = groups.get("refunded") ?? [];',
    '  return {',
    '    count: orders.length,',
    '    paid: paid.length,',
    '    refunded: refunded.length,',
    isExport
      ? [
          '    total: getTotal(paid) / 100,',
          '    total: (getTotal(paid) / 100).toFixed(2),',
        ]
      : ['    total: getTotal(orders),', '    total: getTotal(paid),'],
    '  };',
    '}',
  ]
}
