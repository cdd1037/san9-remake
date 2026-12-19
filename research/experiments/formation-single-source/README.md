# 单张阵纹生成阵位图

这里保留火炮试验的 RGB 预览，供复核取景、阵位和高亮。工具会重新估算背景和明暗，不能用来校验灰度成稿的着色强度。正式客户端不依赖此工具。正式编辑器可以引用共享图片或导入单通道灰度图和简单彩稿，详见[输入约定](../../findings/RE-SAN9PK-0177.md#自定义阵纹方案)和[从彩稿制作灰度阵纹](../../findings/RE-SAN9PK-0177.md#从彩稿制作灰度阵纹)。

在仓库根目录用 Node.js 和 npm 执行以下命令。首次使用或依赖变化时安装依赖，之后只需运行第二条命令。

```powershell
npm ci --prefix research/experiments/formation-single-source --ignore-scripts
node research/experiments/formation-single-source/build.cjs
```

用浏览器打开 `local/generated/research/formation-single-source/preview.html`。清理 `local/` 后重新构建即可。以下两项输入均可省略，全部缺失时可直接导入自己的图片试验倒 T 型阵位。

- `private/research/formation-single-source/cannon.png` 为本机火炮源图，SHA-256 为 `49270272F17E72810C0AB392D6F70DFE844A429C085EC167C0A7CD5BF94AB9CB`。
- `local/generated/content/shared/` 为共享转换包，存在时加载原版对照图。恢复转换包后重新构建即可显示对照。

生成的预览可能内嵌原版资源，预览、截图和私有样本均不提交。
