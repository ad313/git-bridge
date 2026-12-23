export type Route = { Source: string; Target: string }
export type Rule = { Project: string; Revision: number; Branches: string[]; Writes: Route[] | null; Protected: string[] | null }
export type CardProject = { Id: string; Name: string; Rule: Rule }
export type Binding = { Path: string; Identity: string; Empty: boolean }
export type Project = { Card: CardProject; Name: string; Binding: Binding; Disabled: boolean; Roots: Record<string, string[]> | null }
export type Activity = { Time: string; Operation: string; Project: string; Result: string }
export type Device = { Role: string; Root: string; Fingerprint: string; Peer: string; Projects: Project[]; Activity: Activity[] }
export type Selection = { Token: string; Name: string }
export type CardView = { Kind: string; Fingerprint: string; Projects: CardProject[] }
export type Status = { Branch: string; Head: string; State: string; Branches: string[] }
export type BindPlan = { Token: string; Branch: string; Head: string; LocalHistory: string; Binding: Binding }
export type Checkout = { Token: string; From: string; Before: string; To: string; After: string }
export type Commit = { ID: string; Author: string; Date: string; Subject: string; Parents: string[] | null }
export type CommitPage = { Rows: Commit[]; Tip: string; Next: number }
export type Detail = { Commit: Commit; Message: string; Files: { Status: string; Path: string; Added: string; Deleted: string }[] }

type Obj={Mode:string;ID:string;Size:number}
export type Scope={Base:string;Tip:string;Net:number;Changes:number;Commits:{ID:string;Parents:string;Title:string;Branch:string;Author:string;Date:string;Files:number}[];Files:{Path:string;Status:string;Count:number;Tip:string;Branch:string}[]}
export type Block={Left:Obj;Right:Obj;Total:number;Note:string;Added:number;Deleted:number;Stops:number[];Rows:{L:number;R:number;Changed:boolean;Before:string;After:string}[]}
export type Batch={Name:string;Project:string;Digest:string;Path:string;Size:number;Estimate:number;Full:boolean;Transferred:string;Ranges:Scope[]|null;Reasons:string[]|null;Objects:string[]|null;Replies:Record<string,string>;Manifest:{Package:string;Sequence:number;Created:string;Messages:{Kind:string;Branch:string}[];Items:{Heads:{Branch:string}[]}[]}}
export type Snapshot={ID:string;Name:string;Project:string;Branch:string;Status:string;Result:string;Local:string;Tip:string;Package:string;Sequence:number;Remote:Scope;Own:Scope;Missing:string[]|null;Snippets?:Record<string,string>;Conflicts:string[]|null}
export type Receipt={Rows:Snapshot[];Token:string;Source:string;Size:number;Digest:string}
export type Update={Token:string;Branch:string;Before:string;Tip:string;Count:number}
type Bridge = {
 InspectImport(token:string):Promise<Receipt>
 AcceptImport(token:string):Promise<void>
 CancelImport():Promise<void>
 Inbox():Promise<Snapshot[]|null>
 CheckUpdate(id:string):Promise<Update>
 ApplyUpdate(token:string):Promise<void>
 Preview(id:string,branches:string[]):Promise<Batch>
 Publish(digest:string,budget:number,full:boolean,over:boolean):Promise<Batch>
 Retrieve(id:string,mark:boolean):Promise<string>
 Outbox():Promise<Batch[]>
 CancelExport():Promise<void>
 Advertise(id:string,branch:string):Promise<void>
 Control(token:string):Promise<void>
 Scope(req:string,id:string,branch:string,base:string,tip:string,other:string):Promise<Scope>
 Lines(req:string,id:string,branch:string,base:string,tip:string,path:string,offset:number):Promise<Block>
  Device(): Promise<Device>
  Initialize(role: string): Promise<void>
  Choose(kind: string): Promise<Selection>
  InspectCard(file: string): Promise<CardView>
  ImportCard(file: string, verified: string, kind: string): Promise<void>
  ExportCard(file: string, kind: string): Promise<void>
  ExportBasis(id: string, file: string): Promise<void>
  ImportBasis(id: string, file: string): Promise<void>
  AddProject(name: string, file: string, branches: string[], routes: Route[]): Promise<void>
  Rename(id: string, name: string): Promise<void>
  SetProjectActive(id: string, active: boolean): Promise<void>
  PrepareBind(id: string, file: string): Promise<BindPlan>
  ConfirmBind(token: string): Promise<void>
  PrepareCheckout(id: string, branch: string): Promise<Checkout>
  ConfirmCheckout(token: string): Promise<void>
  ReconcileCheckout(): Promise<void>
  DiscardPlans(): Promise<void>
  CancelRead(request: string): Promise<void>
  RepoStatus(request: string, id: string): Promise<Status>
  Commits(request: string, id: string, branch: string, query: string, tip: string, offset: number): Promise<CommitPage>
  Detail(request: string, id: string, branch: string, commit: string): Promise<Detail>
}

export function host(): Bridge {
  const bridge = (window as Window & { go?: { main?: { Bridge?: Bridge } } }).go?.main?.Bridge
  if (!bridge) throw new Error('桌面服务未连接，请从 GitBridge 启动程序打开。')
  return bridge
}

export const cardLabels: Record<string, string> = { invite: '配对邀请', reply: '配对应答', grant: '项目授权' }
export function errorText(error: unknown) {
  return error instanceof Error ? error.message : String(error)
}





