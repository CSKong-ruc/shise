# 拾色 · Shise

[下载 Windows x64 版](https://github.com/CSKong-ruc/shise/releases/download/v1.0.0/Shise-Windows-x64.zip) · [使用说明](使用说明.txt) · [模型和样片来源](licenses/Credits.txt)

拾色在本机 CPU 上给黑白照片上色。拖入照片，左右移动分隔线查看效果，再微调色温和色彩强度，或按相同设置批量导出。照片不会上传。模型根据画面推测颜色，无法确定拍摄时的真实色彩。

![拾色的黑白和彩色对比预览](docs/preview.png)

## 直接运行

1. 从 [Release](https://github.com/CSKong-ruc/shise/releases/tag/v1.0.0) 下载 **Shise-Windows-x64.zip**，完整解压。GitHub 自动生成的 Source code 只含源码和资源。
2. 在 Windows 10 或 11 x64 双击 `Shise.exe`。模型和两个 DLL 须与程序保持在同一目录。运行依赖 .NET Framework 4.8 和 [Visual C++ x64 运行库](https://aka.ms/vs/17/release/vc_redist.x64.exe)，无需 Python 或独立显卡。
3. 打开 JPG、PNG、BMP 或 TIFF，调整效果，另存为 PNG 或 JPEG。多页文件只读取第一页。单张上限为 8000 万像素，大图需更多内存。

程序保留原图的像素尺寸，按拍摄方向调整后的宽高可能互换。导出为每通道 8 位，不复制 EXIF 或 GPS 数据。请另行保存原片。

## 从源码构建

在 Windows x64 的 PowerShell 中进入项目根目录，依次运行以下命令。

```powershell
.\dependencies.ps1
.\src\build.cmd
.\test.ps1
```

第一步联网获取固定版本的 DDColor Tiny 和 ONNX Runtime 1.22.1，核对 SHA-256 后写入根目录。脚本只从官方 wheel 提取两个 DLL。已有完整发布包时，也可以直接把下列三个文件复制到项目根目录，脚本会在本地校验。

- `ddcolor.onnx`
- `onnxruntime.dll`
- `onnxruntime_providers_shared.dll`

第二步使用 .NET Framework 自带的 x64 编译器生成 `Shise.exe`。测试使用内置样片，检查输出尺寸、着色和同名文件保护。运行期间无需联网。

## 命令行

```powershell
.\Shise.exe --convert ".\src\Sample.jpg" ".\color.png" | Out-Null
$LASTEXITCODE
```

输出目录须已存在，文件名须未占用。成功返回 0，转换失败返回 1，参数数量有误返回 2。

## 工作原理

[PhotoIO.cs](src/PhotoIO.cs) 负责解码、方向处理及保存。[ColorEngine.cs](src/ColorEngine.cs) 使用 512 × 512 的灰度输入，通过 [OrtSession.cs](src/OrtSession.cs) 调用模型预测 Lab 色度，再将色度放大，与原图亮度合成。细小物体和轮廓附近可能出现串色。[App.cs](src/App.cs) 和 [Main.xaml](src/Main.xaml) 实现预览与批处理。

## English

[Download the Windows x64 package](https://github.com/CSKong-ruc/shise/releases/download/v1.0.0/Shise-Windows-x64.zip), extract the complete archive and run **Shise.exe**. The Chinese-language app colorizes photos offline using DDColor on CPU. Predicted colors are estimates. For a source build, run the three PowerShell commands above. Only dependency setup needs internet access.

## 许可和致谢

原创应用代码采用 [MIT](LICENSE) 许可。第三方组件和档案照片各自保留原有条款，详见 [Credits](licenses/Credits.txt)。

- [DDColor](https://github.com/piddnad/DDColor) 与 [ipsilondev 的 ONNX 导出](https://huggingface.co/ipsilondev/ddcolor-onnx) 使用 [Apache-2.0](licenses/DDColor-LICENSE.txt)。
- Microsoft ONNX Runtime 的 [MIT 许可](licenses/ONNXRuntime-LICENSE.txt) 和[第三方声明](licenses/ONNXRuntime-ThirdPartyNotices.txt) 随包提供。
- 示例原片为 Ansel Adams 于 1942 年拍摄的 [The Tetons – Snake River](https://www.archives.gov/research/still-pictures/highlights/the-tetons-snake-river)，美国国家档案馆编号 519904。彩色预览是模型生成的结果。
