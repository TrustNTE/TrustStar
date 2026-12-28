# TrustStar 热更新分支（updates）

本分支只存放热更新清单和补丁文件，不放源码，也不与 `main` 合并。
Release 下载页仍然只保留完整更新包 `TrustStar_v*.zip` 与安装包 `TrustStar-setup-v*.exe`，热更新文件放这里。

## 目录约定

```text
vX.Y.Z/
  files.json          # 增量更新清单
  <变化文件或补丁>     # 本版相对上一版有变化的文件
```

每个版本一个目录，版本号与 tag 一致（不带 `v` 前缀的版本号对应 `vX.Y.Z` 目录）。

## 在线地址

- 清单：`https://raw.githubusercontent.com/TrustNTE/TrustStar/updates/vX.Y.Z/files.json`
- 文件：`https://raw.githubusercontent.com/TrustNTE/TrustStar/updates/vX.Y.Z/<文件名>`
- 也可通过 jsDelivr 镜像访问：`https://cdn.jsdelivr.net/gh/TrustNTE/TrustStar@updates/vX.Y.Z/...`

## 使用规则

- `notice.json` 的 `manifest_url_template` / `manifest_sha256` 指向本分支清单；未配置时客户端走完整 zip 更新。
- 热更新失败时客户端回退下载 Release 完整包。
- 只放代码变化的小体积文件（建议单个补丁尽量控制在 20MB 以内），不要放完整 zip、安装包或更新器本体。
- 若某次版本新增了较大资源或不适合增量更新，可不配置清单字段，直接走完整包更新。