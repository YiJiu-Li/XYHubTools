# XYBridge 独立回归入口

在 Windows PowerShell 中从解压后的 `com.yzj.xyhubtools` 目录执行。把参数替换为实际 Unity.exe 路径。已验证 Unity 2022.3.53f1 自带的 Roslyn 与 Mono。

```powershell
& '.\MCP~\Regression\Run-Checks.ps1' -UnityEditorPath 'D:\Unity\2022.3.53f1\Editor\Unity.exe'
```

脚本先核对编译器和源码路径，再在独立临时目录分别编译并运行三个控制台入口，检查失败时返回错误。不会打开 Unity、访问工程场景、修改安装或更新用户级 MCP。每份程序有独立 Main，不要同时编译在一个程序集中。

| 源码 | 预期通过数 | 核心检查 |
| --- | ---: | --- |
| TraceAcceptance.cs | 9 | 独立读者、旧请求、同值写入、并发与溢出、域重载 |
| SemanticAcceptance.cs | 9 | 20 步预检、旧值变化、工程 / 会话隔离、提交后复查、断线不重放 |
| LifecycleAcceptance.cs | 13 | 实际会话模板与可控异步任务。A 迟到，B 持有独立标记或同一对象。空结果、失效组件、取消、外部接管、重复清理 |

第三组的负对照故意绕开保护。应识别迟到和旧写入。受保护组保留迟到事件，写入次数不增加。这里以普通对象模拟共享资源和组件存活，不代表 Unity 或目标设备已验收。

Python 回归建议先复制到单独的临时测试目录，保持 Agent~ 与 MCP~ 相邻，使用无本地缓存文件的干净副本，再运行以下命令。

```powershell
python -B -X utf8 -m unittest discover -s '.\MCP~' -p 'test*.py'
python -B -X utf8 -m unittest discover -s '.\Agent~\tests' -p 'test*.py'
```
