# 广东北江中学漫游 · GitHub Pages 版

访客只需打开校园网址。单人漫游由 GitHub Pages 提供。多人房间由 Render 托管，浏览器访问校园时自动请求房间状态，服务就绪后通过 WSS 加入。站长首次绑定一次，之后无需保持自己的电脑开机，也不用每次手动启动 HTTP 服务。

[GitHub Pages](https://docs.github.com/en/pages/getting-started-with-github-pages/what-is-github-pages) 只托管静态文件，无法在访客打开网页时运行 .NET 进程。这里把网页与房间放在同一 Git 仓库，交给两个平台分别运行。未绑定房间地址时，网页默认提供单人漫游。

先分清两个网址，下面的用户名和服务名都要换成自己的。

| 从哪里复制 | 示例 | 粘贴到哪里 |
| --- | --- | --- |
| GitHub 仓库的 Settings → Pages | `https://youruser.github.io/beijiang/` | Render 服务的 `BJ_SITE_ORIGIN`，也是发给同学的入口 |
| Render 服务页顶部的公开地址 | `https://your-service.onrender.com` | GitHub 的 `docs/config.js` 中的 `multiplayerUrl` |

已经发布过旧版时，先记下原有的房间地址。用新版替换仓库中的运行文件，保留自己的 `docs/config.js` 地址，确认旧分片已移除。若已经有这个 Render 服务，在服务的 Environment 检查 `BJ_SITE_ORIGIN`，等新版 Server 自动部署完成即可，无需再建一个房间。

## 第一步　发布校园网页

1. 解压 GitHub-Pages.zip。用 GitHub Desktop 新建或克隆一个空仓库，把解压出的**全部内容**复制到仓库根目录。确认根部直接看到 `docs/`、`Server/`、`render.yaml`、`README.md`、`.gitignore`、`.gitattributes`。保留 `docs/.nojekyll` 和 `Server/.dockerignore`。不要上传压缩包、外层文件夹或整个开发工作区。
2. 提交到 `main` 并发布或推送仓库。首次公开前确认校园空间、纹理、标识的公开许可和隐私范围。这个仓库包含可下载的运行模型、碰撞和房间源码。请保留 `docs/credits.txt`。未附原始照片集、工程、私人校核记录或测试证书。
3. 在 GitHub 仓库打开 **Settings → Pages → Build and deployment**。选择 **Deploy from a branch**，分支 `main`，目录 `/docs`，保存。参见[发布目录设置](https://docs.github.com/en/pages/getting-started-with-github-pages/configuring-a-publishing-source-for-your-github-pages-site)。
4. 等待发布完成，复制 Pages 显示的实际 **HTTPS 网址**。例如 `https://youruser.github.io/beijiang/`。打开后先试单人模式。若只需单人，至此完成。

## 第二步　让房间自动启动

1. 登录 [Render 控制台](https://dashboard.render.com/)，选择 **New → Blueprint**，授权访问上一步的同一 GitHub 仓库，点 **Connect**。Blueprint 名称可填 `beijiang-campus`，Branch 选 `main`，Blueprint Path 保持根部 `render.yaml`。如果看到了要手填 Build Command 和 Start Command 的表单，请回到 New 选择 Blueprint。[Render 操作说明](https://render.com/docs/infrastructure-as-code)若服务名冲突，可先在文件中修改 name 再提交。[Blueprint 配置说明](https://render.com/docs/blueprint-spec)
2. 按提示填写环境变量 **BJ_SITE_ORIGIN**，粘贴上一步的完整 Pages 网址。例如 `https://youruser.github.io/beijiang/`。如使用自定义域名，以访客最终看到的网址为准。允许多个站点时用英文逗号分隔。浏览器的 Origin 只区分协议、主机、端口，同一域名下不同项目路径共享来源。这个限制不提供用户身份认证。
3. 核对所选套餐、费用和当前额度，再点 **Deploy Blueprint**。模板选用一个 Free Web Service。平台根据 `Server/Dockerfile` 编译并检查通行路线，自动监听平台分配的 [PORT](https://render.com/docs/web-services)。状态变为 Live 后复制实际分配的 HTTPS 地址。在此地址后加 `/health` 应得到包含 `"ok":true` 的 JSON，`/api/status` 应返回 JSON。房间根路径显示 404 属于正常情况。
4. 回 GitHub 编辑 [docs/config.js](docs/config.js)。只把空字符串改成上一步得到的**房间地址**。下面是示意，请换成自己的实际地址，保留行尾逗号。

```js
  multiplayerUrl: "https://your-service.onrender.com",
```

5. 提交到 `main`，等 Pages 更新，刷新校园网址。分享的是 **Pages 网址**。不要把后台网址当作游戏入口。配置中无需填写 /ws、端口、API 密钥、密码或令牌。浏览器会自动使用 HTTPS 和 [WSS](https://render.com/docs/websocket)。

## 第三步　验证联机

- 从两个独立浏览器打开 Pages，分别用不同昵称选“和平漫游”，进入后按住 Tab，双方都应看到两人。按 Enter 输入消息，回车发送。星光互动与和平漫游分房。
- 按 M 打开地图，选择“高三楼连廊”，依次检查综合楼三至六层通往高三楼一至四层的桥。靠近教室墙后转向两侧走廊。
- [Render 免费实例](https://render.com/docs/free) 空闲约 15 分钟可能休眠，首次访问唤醒可能需要约一分钟。浏览器会在入口页预热，进入时自动等候并重试。最长一轮约 110 秒，也可点“先单人进入”。要重新联机，退出到入口后再选房间。没有定时保活任务。免费时数及流量受账户额度约束，休眠、额度耗尽、网络或平台故障可能影响服务。
- 房间在内存中运行，重启或重新部署会清空在线状态，玩家可自动重连。默认最多 24 人，此值为配置上限。公开邀请前请评估聊天管理需求。要关闭星光互动，将 `Server/settings.json` 的 `enableSparkRoom` 改为 false 并提交。

## 维护与排错

| 现象 | 优先检查 |
| --- | --- |
| 页面显示仓库介绍或 404 | 确认发布源是 main 的 /docs，docs/index.html 在正确层级。 |
| 仅可单人 | 打开 Pages 项目网址下的 config.js，核对是否更新到实际 HTTPS 房间地址。 |
| 联机长期等待 | 检查 Render 部署日志、额度和 /health。确认 BJ_SITE_ORIGIN 与地址栏最终域名相同，避免填写 github.com 仓库页面或 Render 域名。 |
| 房间待更新 | 网页与房间的协议或碰撞地图版本不一致。等待两端部署完毕后刷新。 |
| 分片校验失败 | 确认 docs/Build 内全部 campus-*.bin 都已提交，保留文件大小写和二进制内容。不要用 Git LFS 指针替换资源。 |
| 暂停联机 | 清空 multiplayerUrl 并提交即可恢复单人站点。如需停掉云资源，还需在 Render 管理相应服务。 |

更新网页时保持 docs 整套版本一致。Unity 数据按 6 MiB 分片，浏览器通过 HTTPS 下载、校验并合并。353 个校园分区按需加载。更新结构时同步提交服务端 Shared/campus.bin.gz 与网页运行资源。两个平台独立部署，先后完成的间隔内可单人游览。无需把 Unity、Blender、Demo、work、校核对照页或个人素材加入此仓库。

本版本为非官方演示，部分尺寸、楼内结构与景观根据照片推断，不宜用于工程测量或应急引导。已在本地模拟 HTTPS 子路径、延迟启动、双客户端 WSS、掉线恢复与单人回退。实际域名、容器构建、网络通达性和平台额度需在首次部署后核验。
