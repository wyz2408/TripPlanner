# 行程 · TripCloud

Build 27 使用 https://23.95.226.13 。.NET 10 自包含服务采用 ASP.NET Core Identity 和 SQLite WAL。邮箱仅作登录标识，不验证邮箱所有权，不提供邮件找回。注册无需邀请码，可以在后台暂停新注册。密码使用 6 至 128 个字符。

## 部署与管理

- 外部 HTTPS 由 tripcloud-edge 负责。Caddy 2.11.9 仅监听 TCP 443，通过 TLS-ALPN-01 自动管理 Let's Encrypt 短期 IP 证书。反向代理分别连接 127.0.0.1:5138 和 127.0.0.1:5139，保留现有 SSH、TCP 32483 和 UDP 443。配置见 deploy/Caddyfile 及 deploy 下的 systemd 单元。
- [管理后台](https://23.95.226.13/admin) 使用独立管理员密码。仪表盘显示注册、行程、存储与设备统计。用户页可按邮箱或状态查找账户，查看用量、调整配额、注销设备会话或停用账户。最近活动仅统计仍登录的设备，更新间隔约 10 分钟。
- 右上角「更改密码」需要验证当前密码。新密码为 12 至 128 个字符。管理员会话仅驻留内存，1 小时后失效，改密或服务重启使全部管理员会话失效。普通用户登录不受影响。
- 初次配置或离线重置时，以 tripcloud 身份设置环境变量 Cloud__Directory=/var/lib/tripcloud，通过标准输入向 /opt/tripcloud/TripCloud --set-admin-password 提供一行新密码，再重启服务。数据目录仅保存 admin.password 哈希，文件不存在时不启动管理端口。旧 Cloud__AdminKey 已停用。
- API 程序目录为 /opt/tripcloud，数据目录为 /var/lib/tripcloud，存储密钥由 root 在 /etc/tripcloud/credentials 管理，权限 0600。Cloud__StorageKey 是 32 字节随机密钥的 Base64 编码。不要重建已有数据的存储密钥。
- 行程和设置正文使用 AES-GCM 加密。邮箱、设备名、配额、版本和时间等元数据对服务可见。每天 UTC 04:30 生成本机 GPG 加密快照，先解密检查再轮换，保留最近三份。恢复时需要 /etc/tripcloud/backup.key 和原始存储密钥。注销不会立即清除离线备份。未配置异地备份，deploy/snapshot.py 是后续对接 restic 的可选脚本。
- iOS 构建变量 TRIP_CLOUD_ORIGIN 对应正式 HTTPS 地址。首次登录可选择是否复制原本机行程和设置。直接打开 Xcode 工程时需提供同一变量，未配置地址的开发构建保留离线入口。

## iOS 与 Windows 共用的 v1 协议

业务路径前加 /v1/。时间为 Unix 秒，容量为字节，JSON 使用 UTF-8。认证数据与 .trip 独立保存。

- POST auth/register 和 POST auth/login 接收 email、password 及可选 deviceName。成功返回 userId、deviceId、token、expires。会话有效期 30 天，凭据只保存在系统凭据库。连续 6 次密码错误后锁定 10 分钟。
- 登录态统一使用 Authorization Bearer。GET account 返回账户、用量、配额和修订号。GET account/devices 查看设备，DELETE account/devices/{id} 撤销会话，POST account/logout 退出。POST account/password 接收 password、newPassword，修改成功后撤销所有会话。POST account/close 需要当前 password，确认后删除账户及其云端数据。
- GET sync?after=0 按账户修订号返回最多 100 条最新资源状态及 next。成功落盘后才推进游标。GET sync/{kind}/{key} 下载正文，用 ETag 核实修订号。trip 的 key 是项目 ID 的 UTF-8 SHA-256 小写十六进制值，正文是原始 .trip 6.1，最大 10 MiB。settings 的 key 为 platforms 或 appearance，最大 256 KiB。前者使用常用预约平台 v1 文件结构，后者按项目 ID 保存 symbol、tint。
- PUT sync/{kind}/{key}?baseRevision=0&operation={UUID}，请求需带 application/json 与 Content-Length。新建基线为 0，更新用该资源上一修订号。重试复用操作 ID。回收时附 recycledAt，恢复时省略。回收站计入容量，30 天后释放。DELETE 同路径同参数，行程必须先在回收站。删除仍保留修订标记。
- 409 表示先下载新版本再合并，保留冲突副本。507 表示配额或磁盘不足，保留本机修改。任何网络错误都不能当作远端删除。服务端检查交换格式、项目标识和行程日数组，客户端使用完整模型规则校验。

## 验证

在仓库根目录执行 dotnet test server/TripCloud.Tests -c Release。测试使用临时 SQLite、回环地址。iOS 工作流另执行两个本机资料库与内存服务的同步验证，不连接正式服务。

账户头像由 GET account 的 hasAvatar 和 avatarRevision 标识。GET、PUT、DELETE sync/profile/avatar 沿用同步版本和操作 ID 规则。客户端上传 JPEG 正方形图片，最大 512 × 512，文件不超过 512 KiB。服务端解码后重新编码，加密保存并计入账户配额。删除后的版本号仍作为下次上传的 baseRevision。头像不进入 .trip。
