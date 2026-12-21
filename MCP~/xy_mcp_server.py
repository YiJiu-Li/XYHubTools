"""
YZJBridge MCP Server
AI 通过 MCP 协议操控 Unity Editor
无需任何第三方依赖：只用 Python 标准库（2.0 起不再需要 pywin32）

Hub 模式 —— 一个 server 服务所有 Unity 工程
────────────────────────────────────────────────────────
每个 Unity Editor 在 127.0.0.1 上监听一个由系统分配的端口，并把
{host, port, token, projectPath, pid} 写入
    ~/.xybridge/instances/xy-<工程指纹>-<pid>.json
本脚本扫描该目录发现所有存活实例：

  1. --project=<关键字> 命令行参数 / XYBRIDGE_PROJECT 环境变量（显式指定）
  2. 脚本位于工程根目录时推导出的该工程（向后兼容旧的「一工程一脚本」用法）
  3. 唯一存活的实例
  4. 以上都不成立 → 报错并列出候选，用 unity_use_project 切换

因此脚本可以放在任意固定位置（推荐 ~/.xybridge/），
MCP 配置只需写一次，之后导入任何 Unity 工程都不用再改。

文件存在不等于实例存活：Editor 崩溃会留下残留文件，
所以「能否建立 TCP 连接」才是存活判据。
"""

import json, os, re, sys, time, threading, math, hashlib, socket, uuid
from contextlib import contextmanager
import urllib.request, urllib.error, urllib.parse

ROOT = os.path.dirname(os.path.abspath(__file__))
SERVER_VERSION = "2.4.0"
with open(__file__, "rb") as _script_file:
    RUNNING_SCRIPT_SHA256 = hashlib.sha256(_script_file.read()).hexdigest()

# Unity 端（BridgeServer.InstanceDir）写入实例文件的目录，两侧必须一致
INSTANCE_DIR = os.path.join(os.path.expanduser("~"), ".xybridge", "instances")
INSTANCE_SCHEMA = 2
LOOPBACK = "127.0.0.1"

# 显式指定的目标（--project= / XYBRIDGE_PROJECT）
_PROJECT_ARG = None


def _norm(path: str) -> str:
    return os.path.normcase(os.path.normpath(path or ""))


def _canonical(path):
    if not isinstance(path, str) or not path or not os.path.isabs(path):
        return None
    return os.path.realpath(path)


def _same_project(left, right):
    a, b = _canonical(left), _canonical(right)
    return a is not None and b is not None and os.path.normcase(a) == os.path.normcase(b)


def _sanitize(path: str) -> str:
    return (
        path.replace("\\", "_").replace("/", "_").replace(":", "_").replace(" ", "_")
    )


def _load_instance(path: str):
    """读一个实例文件；schema/字段不合法（含旧版管道残留）返回 None。"""
    try:
        with open(path, "r", encoding="utf-8") as stream:
            data = json.load(stream)
    except (OSError, ValueError):
        return None
    if not isinstance(data, dict) or data.get("schema") != INSTANCE_SCHEMA:
        return None
    if data.get("transport") != "tcp":
        return None
    port = data.get("port")
    if (type(port) is not int or not 1 <= port <= 65535 or
            data.get("host", LOOPBACK) != LOOPBACK or not _canonical(data.get("projectPath")) or
            not isinstance(data.get("token"), str) or not data["token"]):
        return None
    data["host"] = data.get("host") or LOOPBACK
    data["path"] = path
    return data


def _is_alive(host: str, port: int, timeout_s: float = 0.25) -> bool:
    """能否建立 TCP 连接 —— 判断实例是否存活的唯一依据。"""
    try:
        probe = socket.create_connection((host, port), timeout=timeout_s)
    except OSError:
        return False
    try:
        probe.close()
    except OSError:
        pass
    return True


def _cleanup_stale(path: str, days: int = 7) -> None:
    """清掉长期失效的残留实例文件。

    只在文件很旧时动手：刚创建的实例可能还在启动，误删会让它彻底发现不了。
    """
    try:
        if time.time() - os.path.getmtime(path) > days * 86400:
            os.remove(path)
    except OSError:
        pass


def list_instances(retries: int = 3):
    """扫描实例目录，返回当前存活的实例列表。

    枚举目录时可能撞上瞬时抖动（文件正在被替换），拿到空结果时短暂重试，
    避免把毫秒级状态误判成「没有实例」。
    """
    for attempt in range(retries):
        try:
            names = sorted(n for n in os.listdir(INSTANCE_DIR) if n.endswith(".json"))
        except OSError:
            names = []
        found = []
        for name in names:
            path = os.path.join(INSTANCE_DIR, name)
            data = _load_instance(path)
            if data is None:
                _cleanup_stale(path)
                continue
            if _is_alive(data["host"], data["port"]):
                found.append(data)
            else:
                _cleanup_stale(path)
        if found:
            return found
        if attempt < retries - 1:
            time.sleep(0.05)
    return []


def _requested_project():
    return _PROJECT_ARG or os.environ.get("XYBRIDGE_PROJECT") or None


def _match_instance(keyword: str, candidates):
    """按工程路径片段匹配实例（大小写不敏感）。返回 (instance, err)。"""
    k = (keyword or "").strip().lower()
    hits = ([i for i in candidates if _same_project(keyword, i.get("projectPath"))]
            if os.path.isabs(keyword or "") else
            [i for i in candidates if k and k in (i.get("projectPath") or "").lower()])
    if len(hits) == 1:
        return hits[0], None
    if not hits:
        return None, f"没有匹配「{keyword}」的 Unity 实例"
    return None, f"「{keyword}」匹配到 {len(hits)} 个实例，请写得更具体"


def _endpoint(inst):
    return "%s:%s" % (inst.get("host", LOOPBACK), inst.get("port", "?"))


def _format_candidates(candidates):
    if not candidates:
        return "（当前没有任何存活的 Unity 实例）"
    body = "\n".join(
        "  - " + (i.get("projectPath") or "?") + "  [" + _endpoint(i) + "]"
        for i in candidates
    )
    return "候选实例：\n" + body + "\n（用 unity_list_projects 可看到每个实例的工程路径与 PID）"


def resolve_target():
    """解析目标实例。返回 (instance, err)；instance 为 None 时 err 说明原因。"""
    live = list_instances()

    want = _requested_project()
    if want:
        inst, err = _match_instance(want, live)
        if err:
            return None, err + "\n" + _format_candidates(live)
        return inst, None

    # 向后兼容：脚本直接放在工程根目录（旧的「一工程一脚本」用法）
    if os.path.isdir(os.path.join(ROOT, "Assets")):
        for inst in live:
            if _norm(inst.get("projectPath")) == _norm(ROOT):
                return inst, None

    if len(live) == 1:
        return live[0], None

    if not live:
        return None, (
            "未发现任何存活的 Unity Bridge。\n"
            "请确认：① Unity 已打开目标工程；"
            "② XYHub > MCP Bridge 面板中「本机服务」正在运行。"
        )

    return None, (
        f"发现 {len(live)} 个 Unity 实例，无法自动确定目标。\n"
        "请用 unity_use_project 指定，或给 server 加 --project=<关键字>。\n"
        + _format_candidates(live)
    )



# ═══════════════ 本机 TCP 客户端（自动重连） ═══════════════
class UnitySocket:
    """到单个 Unity Editor 的常驻连接。

    重连时会重读实例文件：Editor 域重载后端口和 token 都会变，
    沿用旧值只会得到「认证失败」。
    """

    def __init__(self, instance=None, explicit=False):
        self.instance = instance  # 目标实例 dict；None 表示交给 resolve_target() 决定
        self.explicit = explicit  # True = 显式指定，实例消失时不自动改绑
        self._sock = None
        self._token = None
        self._n = 0
        self._lock = threading.RLock()
        self.generation = 0
        self.editor_session = None
        self.editor_info = {}
        self.pipeline_key = None
        self.binding_blocked = False
        self.pipeline_epoch = 0
        self.pipeline_peer = None
        self._buf = b""
        self._peer_closed = False
        self._last_error = None
        self._instance_mtime = 0.0
        self.project_path = (instance or {}).get("projectPath")

    # ── 目标切换 ──
    def set_instance(self, instance, explicit=True):
        """切换目标实例（会断开当前连接）。"""
        with self._lock:
            self.close()
            self.instance = instance
            self.binding_blocked = False
            self.explicit = explicit
            self._last_error = None
            self.project_path = _canonical((instance or {}).get("projectPath"))
            self.generation += 1
            self.pipeline_key = self.pipeline_peer = None

    @property
    def endpoint(self):
        return _endpoint(self.instance) if self.instance else None

    # ── 收发 ──
    def _recv_some(self, timeout_s: float):
        self._sock.settimeout(max(0.001, timeout_s))
        try:
            data = self._sock.recv(65536)
        except socket.timeout:
            raise TimeoutError("timeout")
        if not data:
            raise ConnectionError("closed")
        return data

    def _read_line(self, deadline: float):
        """读到一行（不含换行符）；超时返回 None，对端断开时置 _peer_closed。"""
        idx = self._buf.find(b"\n")
        while idx < 0:
            remaining = deadline - time.monotonic()
            if remaining <= 0:
                return None
            try:
                data = self._recv_some(remaining)
            except TimeoutError:
                continue  # Only the caller deadline expires a silent request.
            except (ConnectionError, OSError):
                self._peer_closed = True
                self.close()
                return None
            self._buf += data
            if len(self._buf) > MAX_RESPONSE_LINE_BYTES:
                # 对端异常/协议错位时避免缓冲区无限增长
                self._peer_closed = True
                self.close()
                return None
            idx = self._buf.find(b"\n")
        line = self._buf[:idx]
        self._buf = self._buf[idx + 1 :]
        return line.decode("utf-8", errors="ignore")

    def _send(self, payload: dict) -> bool:
        try:
            self._sock.sendall((json.dumps(payload) + "\n").encode("utf-8"))
            return True
        except OSError:
            self.close()
            return False

    # ── 连接 ──
    def connect(self, timeout_ms: int = 5000):
        if self.binding_blocked:
            self._last_error = "上次工程绑定失败；请重新绑定"
            return False
        pinned = self.project_path
        if not pinned and _requested_project() and os.path.isabs(_requested_project()):
            pinned = self.project_path = _canonical(_requested_project())
        if self.instance and self.instance.get("path"):
            fresh = _load_instance(self.instance["path"])
            if not fresh or (pinned and not _same_project(pinned, fresh.get("projectPath"))):
                self._last_error = "实例已消失或工程不匹配，未切换到其他工程"
                return False
            self.instance = fresh
        if self.instance is None:
            if self.explicit and not pinned:
                self._last_error = "未固定工程，不解析其他单例"
                return False
            if pinned:
                hits = [i for i in list_instances() if _same_project(pinned, i.get("projectPath"))]
                inst, err = (hits[0], None) if len(hits) == 1 else (None, "绑定工程没有唯一可用的 TCP 实例")
            else:
                inst, err = resolve_target()
            if inst is None:
                self._last_error = err
                return False
            self.instance = inst
        if (self.instance.get("host", LOOPBACK) != LOOPBACK or not _canonical(self.instance.get("projectPath"))
                or (pinned and not _same_project(pinned, self.instance.get("projectPath")))):
            self._last_error = "TCP 实例与固定目标工程不一致"
            return False
        self.project_path = pinned or _canonical(self.instance["projectPath"])
        self._token = self.instance.get("token") or ""
        # 记下这一版实例文件的 mtime：之后每次 call 靠它判断是否发生了域重载
        try:
            self._instance_mtime = os.path.getmtime(self.instance.get("path") or "")
        except OSError:
            self._instance_mtime = 0.0
        deadline = time.monotonic() + max(timeout_ms, 1) / 1000.0
        while time.monotonic() < deadline:
            remaining = deadline - time.monotonic()
            if remaining <= 0:
                break
            try:
                self._sock = socket.create_connection(
                    (self.instance["host"], self.instance["port"]),
                    timeout=max(0.05, min(remaining, 2.0)),
                )
            except OSError:
                self.close()
                time.sleep(0.05)
                continue

            try:
                self._sock.setsockopt(socket.IPPROTO_TCP, socket.TCP_NODELAY, 1)
            except OSError:
                pass
            self._buf = b""
            self._peer_closed = False
            self._last_error = None

            if self._handshake(max(0.001, min(5.0, deadline - time.monotonic()))):
                return True

            self.close()
            return False  # Identity/auth failure is not a reason to try another peer.

        self._last_error = self._last_error or "无法连接 Unity 实例"
        return False

    def _handshake(self, timeout_s: float) -> bool:
        """连接后先 ping 一次。

        既是暖场，也顺便验证 token：令牌不对时能在这里给出明确错误，
        而不是让后面每个工具调用都失败。
        服务端连接后会主动推一条 unity_connected，本循环会跳过它。
        """
        self._n += 1
        hid = str(self._n)
        if not self._send({"id": hid, "type": "ping", "message": "", "token": self._token}):
            self._last_error = "写入连接失败"
            return False

        deadline = time.monotonic() + timeout_s
        while time.monotonic() < deadline:
            line = self._read_line(deadline)
            if line is None:
                break
            try:
                reply = json.loads(line)
            except ValueError:
                continue
            if reply.get("id") != hid and reply.get("reply_to") != hid:
                continue
            if not reply.get("ok"):
                self._last_error = reply.get("error") or "握手被拒绝"
                return False
            session = reply.get("editorSessionId")
            if (not _same_project(self.project_path, reply.get("projectPath")) or
                    type(reply.get("processId")) is not int or reply["processId"] <= 0 or
                    reply["processId"] != self.instance.get("pid") or
                    not isinstance(session, str) or not session or session != self.instance.get("editorSessionId")):
                self._last_error = ("TCP 握手工程、进程或会话不一致，未下发命令。请重新绑定目标工程。"
                                    "若旧 Editor 缺少身份字段，请先核对 XY Hub Tools 插件及其配套 MCP 版本。")
                return False
            self.editor_session = session
            self.editor_info = {k: reply.get(k) for k in
                                ("processId", "projectPath", "editorSessionId", "bridgeVersion", "unityVersion",
                                 "packageRoot", "pipelineRoot", "editorModuleId", "editorAssemblyPath")}
            self.generation += 1
            return True

        self._last_error = self._last_error or "握手超时"
        return False

    # ── 请求 ──
    def _refresh_if_changed(self):
        """实例文件变了就先断开，让 connect() 重读端口与令牌。

        Unity 每次域重载都会换端口和令牌并重写实例文件（文件名不变，内容变）。
        没有这一步时，重载后的**第一次**调用必然撞在已经失效的连接上，
        报「连接已断开」——虽然不会误判成功，但每次改 C# 都要白废一次调用。
        只看 mtime，一次 stat 的成本可以忽略。
        """
        path = (self.instance or {}).get("path")
        if not path:
            return
        try:
            mtime = os.path.getmtime(path)
        except OSError:
            self.close()
            return
        if mtime != self._instance_mtime:
            self.close()

    def call(self, t: str, m: str = "", timeout_s: float = 30.0) -> dict:
        with self._lock:
            self._refresh_if_changed()
            if not self._sock and not self.connect():
                return {"ok": False, "error": self._last_error or "Unity 未连接"}

            if self is UP:
                try:
                    _check_scope()
                except ValueError as e:
                    return {"ok": False, "error": str(e), "code": "binding_changed", "outcomeUnknown": False}
            self._n += 1
            req_id = str(self._n)
            if not self._send({"id": req_id, "type": t, "message": m, "token": self._token,
                               "expectedProjectPath": self.project_path, "expectedEditorSessionId": self.editor_session}):
                return {"ok": False, "error": "写入连接失败；执行结果未知，未自动重放请求", "outcomeUnknown": True, "retryable": False}

            deadline = time.monotonic() + timeout_s
            while time.monotonic() < deadline:
                line = self._read_line(deadline)
                if line is None:
                    break
                try:
                    reply = json.loads(line)
                except ValueError:
                    continue
                if reply.get("id") == req_id or reply.get("reply_to") == req_id:
                    return reply

            # 超时和断开都不能证明操作没执行 —— 一律不自动重放
            peer_closed = self._peer_closed
            self._peer_closed = False
            self.close()
            return {
                "ok": False,
                "outcomeUnknown": True, "retryable": False,
                "error": ("连接已断开" if peer_closed else "响应超时")
                + "；执行结果未知，未自动重放请求",
            }

    def close(self):
        if self._sock:
            self.generation += 1
            self.editor_session = None
            self.editor_info = {}
            try:
                self._sock.close()
            except OSError:
                pass
        self._sock = None
        self._buf = b""


UP = UnitySocket()


# Pipeline HTTP client. No Unity CLI executable or extra Python dependency required.
# Keep unity_cli as a command-line-compatible MCP alias; parsing belongs to Pipeline.
class PipelineToolResult(str):
    def __new__(cls, text, is_error=False):
        result = super().__new__(cls, text)
        result.is_error = is_error
        return result


def tool_result(value):
    """Normalize both transport failures and service JSON failures for MCP."""
    error = getattr(value, "is_error", False)
    text = str(value)
    try:
        data = json.loads(text)
        if isinstance(data, dict):
            error = error or data.get("ok") is False or data.get("success") is False or bool(data.get("error"))
    except (ValueError, TypeError):
        error = error or text.startswith(("❌", "未知:", "❌ 失败"))
    return PipelineToolResult(text, error)


def script_info(path):
    try:
        with open(path, "rb") as stream:
            contents = stream.read()
        result = {"path": os.path.abspath(path), "sha256": hashlib.sha256(contents).hexdigest()}
        if str(path).endswith(".py"):
            # Read declarations only. Never import a user or project copy of the server.
            text = contents.decode("utf-8-sig", errors="replace")
            match = re.search(r'^SERVER_VERSION\s*=\s*"(\d+(?:\.\d+){1,3})"', text, re.M)
            result["version"] = match.group(1) if match else None
            result["toolCount"] = len(re.findall(r'"name"\s*:\s*"unity_[^"]+"', text))
        return result
    except OSError as e:
        return {"path": os.path.abspath(path), "error": str(e), "missing": isinstance(e, FileNotFoundError)}


def _package_artifact(root, name):
    if not _canonical(root):
        return None
    manifest = os.path.join(root, "package.json")
    try:
        with open(manifest, "rb") as stream:
            raw = stream.read(1024 * 1024)
        data = json.loads(raw.decode("utf-8-sig"))
        if data.get("name") != name:
            return None
        return {"root": root, "name": name, "version": data.get("version"),
                "manifestSha256": hashlib.sha256(raw).hexdigest()}
    except (OSError, ValueError, AttributeError):
        return None


def _version_number(value):
    if isinstance(value, str) and re.fullmatch(r"[0-9]{1,9}(?:\.[0-9]{1,9}){1,3}", value):
        return tuple(map(int, value.split(".")))


def _agent_version(path, key, expected):
    try:
        with open(path, "rb") as stream:
            data = json.loads(stream.read(1024 * 1024).decode("utf-8-sig"))
        if isinstance(data, dict) and data.get(key) == expected and _version_number(data.get("version")):
            return data["version"]
    except (OSError, ValueError, RecursionError):
        pass
    return None


def _agent_health(project, pkg, warnings):
    skill = "xy-unity-agent"
    source = _agent_version(os.path.join(pkg["root"], "Agent~", "agent.json"), "id", skill) if pkg else None
    root = os.path.join(project, ".agents", "skills", skill) if _canonical(project) else None
    receipt = os.path.join(root, ".xy-agent-install.json") if root else None
    installed = _agent_version(receipt, "owner", "com.yzj.xyhubtools/" + skill) if receipt else None
    entry = "XY Tools/编辑器工具集 → XY Unity 智能体 → 安装 / 更新当前工程智能体技能包"
    # The receipt is version evidence only. The installer checks all file hashes before any update.
    state = "unknown"
    if source and root:
        if not os.path.lexists(root):
            state = "missing"
        elif not installed or not os.path.isfile(os.path.join(root, "SKILL.md")):
            state = "unverified"
        elif _version_number(installed) < _version_number(source):
            state = "outdated"
        elif _version_number(installed) > _version_number(source):
            state = "newer"
        else:
            state = "version_match"
    if state in ("missing", "outdated"):
        warnings.append({"code": "agent_" + state, "message":
            f"工程技能 {installed or '未安装'}，包内 {source}。请备份本地修改后通过「{entry}」更新。"})
    elif state == "newer":
        warnings.append({"code": "agent_newer", "message":
            f"工程技能 {installed} 高于包内 {source}，请核对插件版本，避免降级。"})
    elif state == "unverified":
        warnings.append({"code": "agent_unverified", "message":
            "工程技能安装记录或 SKILL.md 无法确认，请在「XY Unity 智能体」核对，避免覆盖本地修改。"})
    elif state == "unknown" and pkg:
        warnings.append({"code": "agent_unknown", "message": "无法核对工程技能版本，请检查包内 Agent~/agent.json 和工程路径。"})
    return {"sourceVersion": source, "installedVersion": installed, "receiptPath": receipt, "state": state}


def _version_health(project, editor):
    # Usually the running script is one of the other two copies. Read each file once per check.
    scripts = {}

    def snapshot(path):
        key = _norm(os.path.abspath(path))
        if key not in scripts:
            scripts[key] = script_info(path)
        return scripts[key]

    installed = snapshot(os.path.join(os.path.expanduser("~"), ".xybridge", "xy_mcp_server.py"))
    disk = snapshot(__file__)
    # A confirmed UPM package may live in a cache or outside this project (file dependency).
    root = editor.get("packageRoot") or (os.path.join(project, "Assets", "XYHubTools") if project else None)
    pkg = _package_artifact(root, "com.yzj.xyhubtools")
    source = snapshot(os.path.join(pkg["root"], "MCP~", "xy_mcp_server.py")) if pkg else None
    src_hash, user_hash = (source or {}).get("sha256"), installed.get("sha256")
    src_version = _version_number((source or {}).get("version"))
    user_version = _version_number(installed.get("version"))
    restart = disk.get("sha256") != RUNNING_SCRIPT_SHA256
    from_user = _same_project(__file__, installed.get("path"))
    project_mode = bool(not from_user and not restart and src_hash and src_hash == RUNNING_SCRIPT_SHA256
                        and _same_project(project, editor.get("projectPath"))
                        and _same_project(project, UP.project_path) and not UP.binding_blocked
                        and (_same_project(__file__, source.get("path")) or
                             _norm(os.path.realpath(__file__)).startswith(_norm(_canonical(project)) + os.sep)))
    update, warnings = None, []
    if not source or not src_version or not source.get("toolCount"):
        warnings.append({"code": "source_unknown", "message": "无法确认当前工程的 MCP 安装源，请核对已加载的 XY Hub Tools 包。"})
    elif installed.get("missing"):
        update = True
    elif not user_version or not installed.get("toolCount"):
        warnings.append({"code": "installed_unknown", "message": "用户级 MCP 无法识别，请先检查安装路径及本地修改。"})
    elif user_version > src_version or installed["toolCount"] > source["toolCount"]:
        warnings.append({"code": "installed_newer", "message": "用户级 MCP 版本或工具数量更高，请先核对本工程插件，避免降级。"})
    else:
        update = src_hash != user_hash
    if project_mode and update:
        warnings.append({"code":"shared_install_differs", "severity":"info", "message":
            "当前工程独立 MCP 已与包内脚本匹配。共享安装不同或未安装，不影响当前连接，无需覆盖共享脚本。"})
    elif update:
        detail = ("用户级 MCP 尚未安装" if installed.get("missing") else
                  f"用户级 MCP {installed['version']}（{installed['toolCount']} 个工具）与包内 "
                  f"{source['version']}（{source['toolCount']} 个工具）的脚本哈希不同")
        warnings.append({"code": "mcp_install_required", "message":
            f"{detail}，单独重启无法同步。"
            "请先暂停共享写入、核对并备份差异，再通过「XY Tools/编辑器工具集 → MCP Bridge → 安装 / 更新 MCP」更新并重连客户端。"})
    if restart:
        warnings.append({"code": "mcp_restart_required", "message": "运行脚本与启动时不同或已不可读，请核对脚本路径后重连客户端。"})
    elif src_hash and src_hash != RUNNING_SCRIPT_SHA256:
        warnings.append({"code": "running_differs", "message": "运行中的 MCP 与工程安装源不同，请核对客户端脚本路径及版本。"})
    return {
        "package": pkg, "installed": installed, "projectSource": source, "disk": disk,
        "sourceMatchesInstalled": src_hash == user_hash if src_hash and user_hash else None,
        "sourceMatchesRunning": src_hash == RUNNING_SCRIPT_SHA256 if src_hash else None,
        "runningMatchesInstalled": user_hash == RUNNING_SCRIPT_SHA256 if user_hash else None,
        "runningFromInstalled": from_user, "projectIndependent": project_mode,
        "installUpdateScope": "shared", "activeScriptMatchesSource": bool(src_hash and src_hash == RUNNING_SCRIPT_SHA256 and not restart),
        "restartRequired": restart, "installUpdateRequired": update,
        "agent": _agent_health(project, pkg, warnings), "warnings": warnings,
    }


def bridge_health(project):
    editor = UP.editor_info if _same_project(project, UP.editor_info.get("projectPath")) else {}
    pipe_pkg = _package_artifact(editor.get("pipelineRoot"), "com.unity.pipeline")
    peer, pipe_error = None, None
    if _same_project(project, UP.project_path) and not UP.binding_blocked:
        with UP._lock:
            try:
                if os.path.isfile(os.path.join(project, "Library", "Pipeline", ".unity-pipeline-port")):
                    descriptor = _pipeline_descriptor(project)
                    _verify_pipeline(project, descriptor, 3)
                    peer = UP.pipeline_peer
            except (ValueError, OSError) as e:
                pipe_error = str(e)
    return {
        "version": SERVER_VERSION, "pid": os.getpid(), "scriptPath": os.path.abspath(__file__),
        **_version_health(project, editor),
        "server": {"version": SERVER_VERSION, "pid": os.getpid(),
                                  "path": os.path.abspath(__file__), "runningSha256": RUNNING_SCRIPT_SHA256},
        "editor": ({**editor, "assemblyOnDisk": script_info(editor["editorAssemblyPath"])
                     if editor.get("editorAssemblyPath") else None} if editor else None),
        "pipeline": {"package": pipe_pkg, "verifiedPeer": peer, "identityError": pipe_error},
        "runningSha256": RUNNING_SCRIPT_SHA256,
        "registeredTools": len(ALL_TOOLS), "exposedTools": len(TOOLS),
    }


class _NoRedirect(urllib.request.HTTPRedirectHandler):
    def redirect_request(self, req, fp, code, msg, headers, newurl):
        return None


_PIPELINE_HTTP = urllib.request.build_opener(urllib.request.ProxyHandler({}), _NoRedirect())


def bound_project_path():
    # Pin the verified project across reloads; never silently switch to another editor.
    if UP.binding_blocked:
        raise ValueError("上次工程绑定失败；请重新绑定")
    if UP.project_path:
        return UP.project_path
    want = _requested_project()
    if want and os.path.isabs(want):
        binding = cmd_use_project(want)
        if binding.is_error:
            raise ValueError(str(binding))
        return UP.project_path
    r = UP.call("status", "", timeout_s=5.0)
    path = (r.get("projectPath") or "").strip() if isinstance(r, dict) else ""
    if path and os.path.isabs(path):
        UP.project_path = os.path.realpath(path)
        UP.explicit = True
        return UP.project_path
    raise ValueError("无法确定目标工程，请先用 unity_use_project 绑定 Unity 实例。")


def _pipeline_descriptor(project):
    path = os.path.join(project, "Library", "Pipeline", ".unity-pipeline-port")
    # Heartbeat writes are not atomic. Retry only discovery, never command execution.
    for attempt in range(3):
        try:
            with open(path, encoding="utf-8-sig") as f:
                descriptor = json.load(f)
            if not isinstance(descriptor, dict):
                raise ValueError("Pipeline 服务信息格式无效。")
            port = descriptor.get("port")
            token = descriptor.get("evalToken")
            if type(port) is not int or not 1 <= port <= 65535 or not isinstance(token, str) or not token:
                raise ValueError("Pipeline 服务信息不完整。")
            if not _same_project(descriptor.get("projectPath"), project):
                raise ValueError("Pipeline 服务信息与目标工程不一致。")
            return descriptor
        except (OSError, ValueError):
            if attempt == 2:
                raise ValueError("Pipeline 尚未就绪：请检查 XY 的 Pipeline 安装状态，并等待 Unity 完成编译。") from None
            time.sleep(0.05)


_BINDING_CONTEXT = threading.local()
_BINDING_INCARNATION = uuid.uuid4().hex


def _observe_pipeline(project, descriptor):
    key = (_norm(project), descriptor["port"], descriptor.get("pid"), descriptor.get("startedAt"), descriptor["evalToken"]) if descriptor else None
    if UP.pipeline_key != key:
        UP.pipeline_key = key
        UP.pipeline_epoch += 1
        UP.pipeline_peer = None
    return UP.pipeline_epoch if descriptor else None


def _pipe_snapshot(project):
    path = os.path.join(project, "Library", "Pipeline", ".unity-pipeline-port")
    descriptor = _pipeline_descriptor(project) if os.path.isfile(path) else None
    return _observe_pipeline(project, descriptor)


def _snapshot_local(project):
    return {"projectPath": _norm(project), "editorSessionId": UP.editor_session,
            "generation": UP.generation, "pipelineSession": _pipe_snapshot(project)}


def binding_snapshot(require_tcp=True):
    with UP._lock:
        project = bound_project_path()
        UP._refresh_if_changed()
        if require_tcp and not UP._sock and not UP.connect():
            raise ValueError(UP._last_error or "缺少固定工程的 TCP 会话")
        return _snapshot_local(project)


def _check_scope():
    expected = getattr(_BINDING_CONTEXT, "snapshot", None)
    if expected is not None:
        UP._refresh_if_changed()
    if expected is not None and (UP.binding_blocked or not UP.project_path or _snapshot_local(UP.project_path) != expected):
        raise ValueError("工程或传输会话已改变；旧计划无效，请重新预检")


@contextmanager
def binding_scope(snapshot):
    with UP._lock:
        previous = getattr(_BINDING_CONTEXT, "snapshot", None)
        if not isinstance(snapshot, dict) or (previous is not None and previous != snapshot):
            raise ValueError("无效的批处理会话")
        _BINDING_CONTEXT.snapshot = dict(snapshot)
        try:
            UP._refresh_if_changed()
            _check_scope()
            yield
        finally:
            _BINDING_CONTEXT.snapshot = previous


def _verify_pipeline(project, descriptor, timeout_s):
    # /api/editor_status is an authenticated, read-only GET in Pipeline 1.0.
    # Re-read the descriptor after the GET and send the POST only with the same instance token.
    if not isinstance(descriptor.get("startedAt"), str) or not descriptor["startedAt"]:
        raise ValueError("Pipeline 缺少会话标识，未发送业务请求")
    if type(descriptor.get("pid")) is not int or descriptor["pid"] <= 0:
        raise ValueError("Pipeline 缺少有效进程标识，未发送业务请求")
    req = urllib.request.Request("http://127.0.0.1:%d/api/editor_status" % descriptor["port"],
                                 headers={"Authorization": "Bearer " + descriptor["evalToken"]}, method="GET")
    try:
        with _PIPELINE_HTTP.open(req, timeout=min(timeout_s, 5.0)) as response:
            raw = response.read(256 * 1024 + 1)
        if len(raw) > 256 * 1024:
            raise ValueError("状态超限")
        status = json.loads(raw.decode("utf-8"))
        if not isinstance(status, dict) or not _same_project(project, status.get("projectPath")):
            raise ValueError("状态未确认目标工程")
        if UP.editor_session and descriptor["pid"] != UP.editor_info.get("processId"):
            raise ValueError("TCP 与 Pipeline 不属于同一 Editor 进程")
        fresh = _pipeline_descriptor(project)
        if any(fresh.get(k) != descriptor.get(k) for k in ("port", "evalToken", "pid", "startedAt")):
            _observe_pipeline(project, fresh)
            raise ValueError("握手期间 Pipeline 会话改变")
        _observe_pipeline(project, descriptor)
        UP.pipeline_peer = {"projectPath": project, "pid": descriptor["pid"], "port": descriptor["port"],
                            "startedAt": descriptor["startedAt"], "unityVersion": status.get("unityVersion")}
    except (OSError, ValueError, TypeError) as e:
        raise ValueError("Pipeline 身份核对失败，未发送业务请求：" + str(e)) from None


def pipeline_request(endpoint, payload=None, timeout_s=60, job_handle=None):
    with UP._lock:
        return _pipeline_request_locked(endpoint, payload, timeout_s, job_handle)


def _pipeline_request_locked(endpoint, payload=None, timeout_s=60, job_handle=None):
    timeout_s = float(timeout_s)
    if not math.isfinite(timeout_s) or not 1 <= timeout_s <= 600:
        raise ValueError("timeout 必须在 1 到 600 秒之间。")
    project = bound_project_path()
    descriptor = _pipeline_descriptor(project)
    port, token = descriptor["port"], descriptor["evalToken"]
    started = descriptor.get("startedAt")
    epoch = _observe_pipeline(project, descriptor)
    if job_handle is not None:
        if not _same_project(job_handle["projectPath"], project):
            return False, {"error": "任务属于另一工程，请先切换到任务工程。", "code": "job_project_mismatch", "retryable": False}
        if (not started or job_handle["serverStartedAt"] != started or job_handle.get("pipelineEpoch") != epoch or
                job_handle.get("bindingGeneration") != UP.generation or job_handle.get("bindingServer") != _BINDING_INCARNATION):
            return False, {"error": "Pipeline 已重启或发生域重载，原内存任务已失效。请核实操作结果，不要自动重放。", "code": "job_session_expired", "retryable": False, "outcomeUnknown": True}
    if payload and payload.get("job") and not started:
        return False, {"error": "此 Pipeline 未提供任务会话标识，无法安全跟踪后台任务。", "code": "job_session_unavailable", "retryable": False}
    _check_scope()
    _verify_pipeline(project, descriptor, timeout_s)
    _check_scope()
    data = None if payload is None else json.dumps(payload, ensure_ascii=False).encode("utf-8")
    request = urllib.request.Request(
        "http://127.0.0.1:%d%s" % (port, endpoint), data=data,
        headers={"Authorization": "Bearer " + token, "Content-Type": "application/json"},
        method="GET" if data is None else "POST",
    )
    status = 200
    try:
        with _PIPELINE_HTTP.open(request, timeout=timeout_s) as response:
            raw = response.read().decode("utf-8", errors="replace")
    except urllib.error.HTTPError as e:
        status = e.code
        raw = e.read().decode("utf-8", errors="replace")
    except (urllib.error.URLError, OSError, TimeoutError):
        # An exec may already have run. Automatic replay could duplicate scene edits/builds.
        return False, {"error": "Pipeline 连接中断或超时，未自动重放。读取可重试；修改结果未知，请先查询状态。", "code": "transport_interrupted", "retryable": payload is None, "outcomeUnknown": payload is not None}
    try:
        result = json.loads(raw)
    except ValueError:
        return False, {"error": "Pipeline 返回了非 JSON 响应。", "code": "invalid_response", "httpStatus": status, "outcomeUnknown": payload is not None}
    if not isinstance(result, dict):
        return False, {"error": "Pipeline 响应格式无效。", "httpStatus": status, "outcomeUnknown": payload is not None, "retryable": payload is None}
    if status >= 400:
        result.setdefault("httpStatus", status)
        if job_handle is not None and status == 404:
            result.setdefault("code", "job_unavailable")
            result.setdefault("recovery", "任务不存在、已过保留期或该服务不支持任务接口。请核实结果，不要自动重放。")
    ok = 200 <= status < 300 and result.get("success") is not False and not result.get("error") and result.get("state") not in ("failed", "canceled")
    submitted = result.get("result")
    if isinstance(submitted, dict) and submitted.get("success") is False:
        ok = False
    if ok and payload and payload.get("job") and isinstance(submitted, dict) and submitted.get("jobId"):
        result["xyJob"] = {"id": submitted["jobId"], "projectPath": project, "serverStartedAt": started,
                           "pipelineEpoch": epoch, "bindingGeneration": UP.generation, "bindingServer": _BINDING_INCARNATION}
    return ok, result


def run_pipeline_tool(name, args):
    try:
        if not isinstance(args, dict):
            raise ValueError("工具参数必须是 JSON 对象。")
        timeout = float(args.get("timeout", 60))
        if not math.isfinite(timeout) or not 1 <= timeout <= 600:
            raise ValueError("timeout 必须在 1 到 600 秒之间。")
        if name == "unity_pipeline_commands":
            for key in ("command", "query", "tag", "detail"):
                if key in args and not isinstance(args[key], str):
                    raise ValueError(key + " 必须是字符串。")
            command = args.get("command")
            if command and any(key in args for key in ("query", "tag", "detail", "offset", "limit")):
                raise ValueError("command 精确查询不能与筛选或分页参数混用。")
            detail = args.get("detail", "compact" if args.get("query") or args.get("tag") else "tags")
            if detail not in ("full", "compact", "tags"):
                raise ValueError("detail 必须是 full、compact 或 tags。")
            query = {"detail": "full" if command else detail}
            if command:
                query["query"] = command
            else:
                query.update({k: args[k] for k in ("query", "tag") if args.get(k)})
                for key, default, minimum in (("offset", 0, 0), ("limit", 50, 1)):
                    value = args.get(key, default)
                    if type(value) is not int or value < minimum or (key == "limit" and value > 200):
                        raise ValueError(key + " 必须是有效整数（offset >= 0，limit 为 1–200）。")
                    query[key] = value
            ok, result = pipeline_request("/api/commands?" + urllib.parse.urlencode(query), timeout_s=timeout)
            if ok and command:
                # Pipeline 1.0 separates the fully-qualified command ("editor status")
                # from its group-local name ("status"). Older releases used name for both.
                matches = [c for c in result.get("commands", [])
                           if c.get("command") == command or c.get("name") == command]
                if not matches:
                    ok, result = False, {"error": "未知 Pipeline 命令: " + command}
                else:
                    result = {"commands": matches, "count": len(matches), "total": len(matches), "server": result.get("server")}
            elif ok and isinstance(result.get("count"), int) and isinstance(result.get("total"), int):
                next_offset = result.get("offset", 0) + result["count"]
                result["nextOffset"] = next_offset if next_offset < result["total"] else None
        elif name == "unity_pipeline_job":
            job = args.get("job")
            action = args.get("action", "status")
            if not isinstance(job, dict) or any(not isinstance(job.get(k), str) or not job[k] for k in ("id", "projectPath", "serverStartedAt")):
                raise ValueError("job 必须是提交任务返回的完整 xyJob 对象。")
            if action not in ("status", "cancel"):
                raise ValueError("action 必须是 status 或 cancel。")
            endpoint = "/api/job?" + urllib.parse.urlencode({"id": job["id"]}) if action == "status" else "/api/job/cancel"
            ok, result = pipeline_request(endpoint, None if action == "status" else {"id": job["id"]}, timeout, job_handle=job)
        elif name == "unity_cli":
            spec = args.get("spec", "")
            if not isinstance(spec, str):
                raise ValueError("spec 必须是字符串。")
            payload = {"commandLine": spec, "timeout": int(timeout * 1000)} if spec.strip() else None
            ok, result = pipeline_request("/api/exec" if payload else "/api/commands?detail=compact", payload, timeout)
            if ok and payload is None:
                return PipelineToolResult(compact_command_list(json.dumps(result, ensure_ascii=False)))
        else:
            command = args.get("command")
            parameters = args.get("parameters", {})
            if not isinstance(command, str) or not command.strip() or not isinstance(parameters, dict):
                raise ValueError("command 必须是非空字符串，parameters 必须是对象。")
            job = args.get("job", False)
            if type(job) is not bool:
                raise ValueError("job 必须是布尔值。")
            payload = {
                "command": command, "parameters": parameters, "timeout": int(timeout * 1000)
            }
            if job:
                payload["job"] = True
            ok, result = pipeline_request("/api/exec", payload, timeout)
        return PipelineToolResult(json.dumps(result, ensure_ascii=False), not ok)
    except (ValueError, TypeError, OSError) as e:
        return PipelineToolResult(json.dumps({"error": str(e), "code": "client_validation_or_discovery_failed"}, ensure_ascii=False), True)


def compact_command_list(txt: str) -> str:
    """把 `unity command` 的完整 JSON 清单压成「name — description [tags]」逐行。

    160 条命令带完整参数 schema 的 JSON 有 2 万+ 字符，直接丢给模型既浪费又会被截断。
    """
    try:
        d = json.loads(txt)
        cmds = d.get("commands") or (d.get("data") or {}).get("commands") or []
    except Exception:
        return txt
    if not cmds:
        return txt

    lines = ["共 %d 个命令（官方 com.unity.pipeline）:" % len(cmds)]
    for c in cmds:
        desc = (c.get("description") or "").replace("\n", " ").strip()
        if len(desc) > 80:
            desc = desc[:80] + "…"
        tags = ",".join(c.get("tags") or [])
        lines.append(
            "  %-36s %s%s"
            % (c.get("name", "?"), desc, ("  [" + tags + "]") if tags else "")
        )
    lines.append("")
    lines.append(
        "用 unity_pipeline_commands 的 command 参数查看指定命令的完整参数表。"
    )
    return "\n".join(lines)


# ═══════════════ 多工程：列举 / 切换 ═══════════════
def probe_instance(inst, timeout_s: float = 3.0):
    """临时连一次目标实例取 status，用于展示工程路径与 PID。失败返回 None。"""
    tmp = UnitySocket(inst, explicit=True)
    try:
        if not tmp.connect(timeout_ms=int(timeout_s * 1000)):
            return None
        r = tmp.call("status", "", timeout_s=timeout_s)
        if not r.get("ok"):
            return None
        path = (r.get("projectPath") or "").rstrip("\\/")
        return {
            "projectPath": path,
            "projectName": os.path.basename(path) if path else "",
            "processId": r.get("processId", ""),
        }
    except Exception:
        return None
    finally:
        tmp.close()


def cmd_list_projects() -> str:
    live = list_instances()
    if not live:
        return (
            "未发现任何存活的 Unity Bridge。\n"
            "请确认 Unity 已打开目标工程，且 XYHub > MCP Bridge 面板中「本机服务」正在运行。"
        )
    bound = UP.endpoint
    lines = [f"发现 {len(live)} 个 Unity 实例（当前绑定：{bound or '未绑定'}）", ""]
    for inst in live:
        mark = "●" if _endpoint(inst) == bound else "○"
        info = probe_instance(inst)
        if info:
            lines.append(f"{mark} {info['projectName'] or '(未知工程)'}")
            lines.append(f"     path : {info['projectPath'] or '?'}")
            lines.append(f"     pid  : {info['processId']}")
            lines.append(f"     addr : {_endpoint(inst)}")
        else:
            name = os.path.basename((inst.get("projectPath") or "").rstrip("\\/")) or "?"
            lines.append(f"{mark} {name}")
            lines.append("     （探测失败：可能正在域重载或正忙）")
            lines.append(f"     addr : {_endpoint(inst)}")
    lines.append("")
    lines.append('用 unity_use_project "<工程名或路径片段>" 切换目标。')
    return "\n".join(lines)


def cmd_use_project(keyword: str) -> str:
    keyword = (keyword or "").strip()
    with UP._lock:
        # Invalidate before resolving even a failed switch: never keep writing to the old project.
        UP.set_instance(None)
        UP.project_path = _canonical(keyword)
        UP.explicit = True
        UP.binding_blocked = True
        if not keyword:
            return PipelineToolResult("❌ 请提供工程名或绝对路径", True)
        project = _canonical(keyword)
        live = list_instances()
        inst, err = _match_instance(keyword, live)
        if inst is not None:
            UP.set_instance(inst)
            UP.binding_blocked = False
            if UP.connect():
                return PipelineToolResult("已绑定并核验 TCP 工程：" + UP.project_path)
            failure = UP._last_error
            UP.binding_blocked = True
            return PipelineToolResult("❌ " + str(failure), True)
        if not project or not os.path.isdir(project) or any(_same_project(project, i.get("projectPath")) for i in live):
            return PipelineToolResult("❌ " + str(err), True)
        try:
            descriptor = _pipeline_descriptor(project)
            _verify_pipeline(project, descriptor, 5.0)
            _observe_pipeline(project, descriptor)
        except (OSError, ValueError) as e:
            return PipelineToolResult("❌ " + str(e), True)
        UP.binding_blocked = False
        return PipelineToolResult("已绑定并核验 Pipeline 工程（没有该工程的 TCP 实例）：" + project)


ADVANCED_MESSAGES = {
    "unity_shadergraph": "shadergraph",
    "unity_physics": "physics",
    "unity_profiler": "profiler",
    "unity_trace": "trace_read",
    "unity_asset_preview": "asset_preview",
    "unity_frame_debugger": "frame_debugger",
}


def run_advanced_tool(name, args):
    # 保留数字和布尔类型；不重放可能修改资源的请求。
    r = UP.call(ADVANCED_MESSAGES[name], json.dumps(args, ensure_ascii=False), timeout_s=60)
    if not r.get("ok"):
        return json.dumps({"ok": False, "error": r.get("error", r.get("message", "Unity 请求失败"))}, ensure_ascii=False)
    message = r.get("message", "")
    return message if isinstance(message, str) else json.dumps(message, ensure_ascii=False)


# ═══════════════ 工具定义 ═══════════════
ALL_TOOLS = [
    {
        "name": "unity_ping",
        "description": "检查 Unity Editor 工程与会话身份，提示 MCP 或当前工程技能版本差异。",
        "inputSchema": {"type": "object", "properties": {}, "required": []},
    },
    {
        "name": "unity_status",
        "description": "只读核对 Unity 状态、包和 Editor 协议、MCP 运行/安装/包内脚本哈希与工具数、工程技能版本，区分更新与重启提示。",
        "inputSchema": {"type": "object", "properties": {}, "required": []},
    },
    {
        "name": "unity_list_projects",
        "description": "列出所有存活的 Unity 实例（工程路径、PID、当前绑定）。同时开着多个 Unity 工程时先用它确认目标。",
        "inputSchema": {"type": "object", "properties": {}, "required": []},
    },
    {
        "name": "unity_use_project",
        "description": "把当前会话绑定到指定的 Unity 实例（多开 Unity 时切换目标）。参数写工程名或路径的一部分即可，如 'XY_Editor'。",
        "inputSchema": {
            "type": "object",
            "properties": {
                "project": {"type": "string", "description": "工程名或路径片段"}
            },
            "required": ["project"],
        },
    },
    {
        "name": "unity_execute_code",
        "description": "在 Unity 中执行 C# 代码。可访问 UnityEngine/UnityEditor 所有 API、GameObject.Find()、AssetDatabase 等。用 print() 输出结果、printJson() 输出 JSON。",
        "inputSchema": {
            "type": "object",
            "properties": {"code": {"type": "string", "description": "C# 代码"}},
            "required": ["code"],
        },
    },
    {
        "name": "unity_select_asset",
        "description": "在 Project 窗口中选中并高亮资源",
        "inputSchema": {
            "type": "object",
            "properties": {"asset_path": {"type": "string"}},
            "required": ["asset_path"],
        },
    },
    {
        "name": "unity_import_assets",
        "description": "强制导入资源（多个路径用 \\n 分隔）",
        "inputSchema": {
            "type": "object",
            "properties": {"paths": {"type": "string"}},
            "required": ["paths"],
        },
    },
    {
        "name": "unity_refresh_asset_database",
        "description": "刷新 Asset Database（重新扫描资源）",
        "inputSchema": {"type": "object", "properties": {}, "required": []},
    },
    {
        "name": "unity_recompile_scripts",
        "description": "触发脚本重编译",
        "inputSchema": {"type": "object", "properties": {}, "required": []},
    },
    {
        "name": "unity_trace",
        "description": "只读分页读取显式探针和可选 Play Mode 观察事件。observed 是组件采样或媒体回调，不能证明业务入口或资源写入。每个客户端保留自己的 nextCursor，gap 表明证据不连续。",
        "inputSchema": {"type": "object", "additionalProperties": False, "properties": {
            "cursor": {"type": "string", "description": "上页 nextCursor；首次可省略"},
            "limit": {"type": "integer", "minimum": 1, "maximum": 256, "default": 128}
        }}
    },
    {
        "name": "unity_get_console_logs",
        "description": "读取最近 N 条 Unity Console 日志（默认 50）",
        "inputSchema": {
            "type": "object",
            "properties": {"count": {"type": "number", "description": "日志条数"}},
            "required": [],
        },
    },
    {
        "name": "unity_clear_console",
        "description": "清空日志缓冲区",
        "inputSchema": {"type": "object", "properties": {}, "required": []},
    },
    {
        "name": "unity_get_selection",
        "description": "获取当前选中对象（名称/类型/路径/InstanceID）",
        "inputSchema": {"type": "object", "properties": {}, "required": []},
    },
    {
        "name": "unity_find_assets",
        "description": "按名称/类型搜索资源（AssetDatabase.FindAssets 语法，如 t:Prefab Player）",
        "inputSchema": {
            "type": "object",
            "properties": {"filter": {"type": "string"}},
            "required": ["filter"],
        },
    },
    {
        "name": "unity_get_scene_graph",
        "description": "获取场景层级结构（指定深度，0=无限）",
        "inputSchema": {
            "type": "object",
            "properties": {"depth": {"type": "number", "description": "层级深度"}},
            "required": [],
        },
    },
    {
        "name": "unity_get_scene_roots",
        "description": "获取场景根 GameObject 名称列表（轻量版）",
        "inputSchema": {"type": "object", "properties": {}, "required": []},
    },
    {
        "name": "unity_play_mode",
        "description": "只读：查询 Editor 是否在 Play Mode（不切，避免域重载卡 Bridge）",
        "inputSchema": {"type": "object", "properties": {}, "required": []},
    },
    {
        "name": "unity_screenshot",
        "description": "[已弃用] 截图返回 base64（巨大 JSON 卡传输）。改用 unity_screenshot_to_file 直接写文件",
        "inputSchema": {
            "type": "object",
            "properties": {
                "target": {"type": "string", "description": "game 或 scene"}
            },
            "required": [],
        },
    },
    {
        "name": "unity_get_component",
        "description": "读取 GameObject 组件属性。格式: 目标名称|组件类型(可选)。如 'Main Camera' 或 'Main Camera|UnityEngine.Camera'",
        "inputSchema": {
            "type": "object",
            "properties": {"target": {"type": "string"}},
            "required": ["target"],
        },
    },
    {
        "name": "unity_set_property",
        "description": "修改 GameObject 组件属性（走 Undo，可 Ctrl+Z 撤销）。格式: 目标名称|属性路径|值。属性路径支持友好名和序列化名，如 'Main Camera|Transform.localPosition|1,2,3' 或 'Cube|m_LocalScale.x|2'。拒绝选择歧义和无法证明的字段；支持 bool、Int32、float/double、string、非 Flags Int32 CLR 枚举、Vector2/3/4、Color、可证明类型的资源引用。显式 null 才可清空。目标限定编辑态场景，名称含禁用对象；可用 gid:、iid: 或 scene:Assets/X.unity::Root/Child。",
        "inputSchema": {
            "type": "object",
            "properties": {
                "spec": {"type": "string", "description": "目标名称|属性路径|值"}
            },
            "required": ["spec"],
        },
    },
    {
        "name": "unity_get_prefab_structure",
        "description": "读取 Prefab 内部结构（子物体层级 + 每个物体的组件名列表）。参数为 Prefab 资源路径或名称，如 'Assets/Prefabs/Enemy.prefab'。",
        "inputSchema": {
            "type": "object",
            "properties": {
                "asset_path": {"type": "string", "description": "Prefab 路径或名称"}
            },
            "required": ["asset_path"],
        },
    },
    {
        "name": "unity_screenshot_to_file",
        "description": "截取 Game/Scene 视图并直接写入磁盘 PNG（推荐；避免 base64 巨大 JSON）。参数: target|path，path 留空写到 项目根/TempScreenshots/shot_*.png",
        "inputSchema": {
            "type": "object",
            "properties": {
                "spec": {"type": "string", "description": "target|path，例如 'scene|' 或 'game|C:/shots/a.png'"}
            },
            "required": ["spec"],
        },
    },
    {
        "name": "unity_subscribe",
        "description": "订阅 Unity 主动事件（console/compile/scene 逗号分隔，all 订阅全部）。subscribe=订阅；poll_events 拉取累积事件。",
        "inputSchema": {
            "type": "object",
            "properties": {
                "types": {"type": "string", "description": "all 或 console,compile,scene"}
            },
            "required": [],
        },
    },
    {
        "name": "unity_subscribe_status",
        "description": "查询当前事件订阅状态（含队列深度）",
        "inputSchema": {"type": "object", "properties": {}, "required": []},
    },
    {
        "name": "unity_poll_events",
        "description": "拉取累积事件。参数: timeout_ms|max_items，例: '500|10'（等 500ms 最多拿 10 条）",
        "inputSchema": {
            "type": "object",
            "properties": {
                "spec": {"type": "string", "description": "timeout_ms|max_items，例 '500|10'"}
            },
            "required": [],
        },
    },
    {
        "name": "unity_unsubscribe",
        "description": "取消事件订阅并清空队列",
        "inputSchema": {"type": "object", "properties": {}, "required": []},
    },
    {
        "name": "unity_cli",
        "description": (
            "直接调用 Pipeline HTTP，无需安装 Unity CLI；兼容命令字符串入口"
            "（构建、测试、烘焙、动画、Project Settings、包管理、script run 热更等），"
            "走 HTTP 回环，与本 Bridge 的本机 TCP 通道互不影响。"
            "Pipeline 1.0 spec 写「分组命令 参数...」，例：'editor status'、'editor recompile'、"
            "'script eval --code \"return 1+1;\"'、'scene get_hierarchy --path Assets/Scenes/Main.unity'、"
            "'editor set_auto_tick --enabled true'。留空则列出全部可用命令。"
            "异步命令需要按实时 Schema 轮询对应的状态命令。"
        ),
        "inputSchema": {
            "type": "object",
            "properties": {
                "spec": {
                    "type": "string",
                    "description": "命令名与参数；留空则列出全部可用命令",
                },
                "timeout": {
                    "type": "number",
                    "description": "超时秒数，默认 60，上限 600",
                },
            },
            "required": [],
        },
    },
]

ALL_TOOLS.extend([
    {
        "name": "unity_pipeline",
        "description": "直接调用官方 Pipeline HTTP 命令。先用 unity_pipeline_commands 查询实时参数规范。耗时调用可用 job=true，凭返回的 xyJob 查询后台任务；任务完成仅代表命令返回，build 等异步命令仍需查询各自 *_status。超时不自动重放。",
        "inputSchema": {"type": "object", "properties": {
            "command": {"type": "string", "description": "Pipeline 命令名"},
            "parameters": {"type": "object", "description": "命令参数，保留数字、布尔、数组等 JSON 类型"},
            "job": {"type": "boolean", "description": "以官方后台任务提交，返回 xyJob 供 unity_pipeline_job 查询。任务不跨域重载保留。默认 false"},
            "timeout": {"type": "number", "minimum": 1, "maximum": 600, "description": "超时秒数，默认 60"}
        }, "required": ["command"]}
    },
    {
        "name": "unity_pipeline_commands",
        "description": "按需发现官方实时命令。无参数返回分类索引；用 tag 或 query 获取精简列表（默认每页 50 条），按 nextOffset 翻页；最后用 command 获取单条命令完整 schema。保留英文原始规范，新增命令自动可用。",
        "inputSchema": {"type": "object", "properties": {
            "command": {"type": "string", "description": "精确命令名，返回完整 schema，不能与筛选或分页混用"},
            "query": {"type": "string", "description": "匹配命令名、说明或标签的子串"},
            "tag": {"type": "string", "description": "分类及其子分类，如 assets 或 baking/lighting"},
            "detail": {"type": "string", "enum": ["tags", "compact", "full"], "description": "无筛选默认 tags，有 query/tag 默认 compact；full 包含参数"},
            "offset": {"type": "integer", "minimum": 0},
            "limit": {"type": "integer", "minimum": 1, "maximum": 200},
            "timeout": {"type": "number", "minimum": 1, "maximum": 600}
        }, "required": []}
    },
    {
        "name": "unity_pipeline_job",
        "description": "查询或请求取消官方后台任务。原样传入提交时返回的 xyJob，先绑定其工程。服务重启或域重载后会报告任务失效，不会重放。running 任务取消是协作式的，需继续查询终态；已完成任务仅在官方保留期内可查。",
        "inputSchema": {"type": "object", "properties": {
            "job": {"type": "object", "properties": {
                "id": {"type": "string"}, "projectPath": {"type": "string"}, "serverStartedAt": {"type": "string"}
            }, "required": ["id", "projectPath", "serverStartedAt"]},
            "action": {"type": "string", "enum": ["status", "cancel"], "default": "status"},
            "timeout": {"type": "number", "minimum": 1, "maximum": 600}
        }, "required": ["job"]}
    }
])

ALL_TOOLS.extend([
    {
        "name": "unity_shadergraph",
        "description": "Shader Graph 读写，使用 Unity GraphData API。先用 status 检查支持，再用 nodes/properties 获取 ID 和槽位。写入前用 close 关闭图窗口；undo 回滚自动保存的文件快照。节点类型支持短名，连接支持槽位 ID 或名称。",
        "inputSchema": {"type": "object", "properties": {
            "op": {"type": "string", "enum": ["status", "list", "info", "nodes", "edges", "properties", "add_property", "set_property_default", "create", "open", "close", "undo", "add_node", "remove_node", "move_node", "connect", "disconnect", "set_value", "node_types"]},
            "path": {"type": "string", "description": "Assets/ 下的 .shadergraph 路径"},
            "nodeType": {"type": "string", "description": "节点类型，如 Add、Multiply、Property"},
            "nodeId": {"type": "string"},
            "propertyId": {"type": "string", "description": "黑板属性 objectId"},
            "name": {"type": "string", "description": "新增属性名"},
            "type": {"type": "string", "enum": ["float", "vector2", "vector3", "vector4", "color", "bool", "texture2d"]},
            "x": {"type": "number"}, "y": {"type": "number"},
            "outputNodeId": {"type": "string"}, "outputSlotId": {"type": "integer"},
            "outputSlot": {"type": "string", "description": "输出槽名，如 Out"},
            "inputNodeId": {"type": "string"}, "inputSlotId": {"type": "integer"},
            "inputSlot": {"type": "string", "description": "输入槽名，如 A、Base Color"},
            "field": {"type": "string", "description": "set_value 字段，默认 m_Value"},
            "value": {"type": "string", "description": "数值或逗号分隔向量，如 0.5、1,0,0,1"},
            "template": {"type": "string", "enum": ["lit", "unlit", "sprite_lit", "sprite_unlit", "blank"]},
            "overwrite": {"type": "boolean"}, "filter": {"type": "string"},
            "max": {"type": "integer"}, "withSlots": {"type": "boolean"}
        }, "required": ["op"]}
    },
    {
        "name": "unity_physics",
        "description": "只读物理查询：射线、球形、盒形和重叠检测。坐标为 x,y,z 字符串，返回命中对象、距离、点及法线。layerMask 支持层名或整型掩码字符串。",
        "inputSchema": {"type": "object", "properties": {
            "op": {"type": "string", "enum": ["raycast", "raycast_all", "spherecast", "spherecast_all", "boxcast", "linecast", "overlap_sphere", "overlap_box"]},
            "origin": {"type": "string"}, "direction": {"type": "string"},
            "position": {"type": "string"}, "from": {"type": "string"}, "to": {"type": "string"},
            "maxDistance": {"type": "number"}, "radius": {"type": "number"},
            "halfExtents": {"type": "string", "description": "盒的半尺寸 x,y,z"},
            "rotation": {"type": "string", "description": "四元数 x,y,z,w"},
            "layerMask": {"type": "string"}, "queryTriggers": {"type": "boolean"},
            "maxResults": {"type": "integer"}
        }, "required": ["op"]}
    },
    {
        "name": "unity_profiler",
        "description": "性能采样：status 查询状态；start 后等待编辑器渲染几帧，再用 stats/overview 获取 CPU、GC、内存和渲染统计；stop 停止；save 保存 .raw。无帧时返回 pending，请稍后查询。",
        "inputSchema": {"type": "object", "properties": {
            "op": {"type": "string", "enum": ["status", "start", "stop", "stats", "overview", "save"]},
            "deep": {"type": "boolean", "description": "深度采样，开销大"},
            "gpu": {"type": "boolean"}, "reset": {"type": "boolean"},
            "frames": {"type": "integer", "description": "stats 最近帧数"},
            "area": {"type": "string", "description": "overview 区域，如 CPU、Rendering、Memory、GPU"},
            "path": {"type": "string", "description": "save 输出 .raw 路径"}
        }, "required": ["op"]}
    },
    {
        "name": "unity_asset_preview",
        "description": "将材质、Prefab、贴图或图标渲染为 PNG，返回磁盘路径。op=get 用 path；batch 用 paths。预览异步生成时返回 pending=true，稍后重试。",
        "inputSchema": {"type": "object", "properties": {
            "op": {"type": "string", "enum": ["get", "batch"]},
            "path": {"type": "string", "description": "Assets/ 下的资源路径"},
            "paths": {"type": "string", "description": "逗号或换行分隔的资源路径"},
            "width": {"type": "integer", "minimum": 32, "maximum": 1024},
            "height": {"type": "integer", "minimum": 32, "maximum": 1024},
            "transparent": {"type": "boolean"}, "maxResults": {"type": "integer"}
        }, "required": ["op"]}
    },
    {
        "name": "unity_frame_debugger",
        "description": "帧调试：status 查询；enable/disable 开关捕获；events/details 获取事件；summary 汇总 DrawCall、三角形、着色器及合批中断原因。捕获后可能返回 pending，请等待编辑器渲染一帧再查询。",
        "inputSchema": {"type": "object", "properties": {
            "op": {"type": "string", "enum": ["status", "enable", "disable", "events", "details", "summary"]},
            "offset": {"type": "integer"}, "limit": {"type": "integer"},
            "index": {"type": "integer"}, "keepEnabled": {"type": "boolean", "description": "summary 后保留捕获"}
        }, "required": ["op"]}
    }
])

BATCH_TOOLS = {
    "unity_set_property", "unity_get_component", "unity_get_scene_graph", "unity_get_scene_roots",
    "unity_get_selection", "unity_find_assets", "unity_get_prefab_structure", "unity_physics",
}
ALL_TOOLS.append({
    "name": "unity_batch",
    "description": "默认 schemaOnly 离线校验 steps 结构；semantic 在 Editor 主线程只读预检整批 unity_set_property 并返回旧值、新值、稳定目标与短时 planId。execute 只传一次 planId，提交前重查整批并逐步读回；不是事务，不自动回滚或重放。dry_run=false 兼容纯只读断言批次。",
    "inputSchema": {"type": "object", "additionalProperties": False, "properties": {
        "mode": {"type":"string","enum":["schemaOnly","semantic","execute"]},
        "planId": {"type":"string","description":"semantic 预检生成；同一工程与连接会话一次性使用"},
        "dry_run": {"type": "boolean", "default": True},
        "steps": {"type": "array", "minItems": 1, "maxItems": 50, "items": {
            "type": "object", "additionalProperties": False, "properties": {
                "tool": {"type": "string", "enum": sorted(BATCH_TOOLS)},
                "arguments": {"type": "object"},
                "expect": {"type": "object", "additionalProperties": False, "properties": {
                    "path": {"type": "string", "description": "JSON 路径，如 hit、roots.0；空串表示整个结果"},
                    "equals": {"description": "期望的 JSON 值"}
                }, "required": ["path", "equals"]}
            }, "required": ["tool", "arguments"]
        }}
    }}
})
ALL_TOOLS.append({
    "name": "unity_audit_module",
    "description": "Unity 采集事实，按规则包（Agent~/rules/<pack>/rules.json）返回结构化发现。默认只读，只有明确指定 indexPersistence=readWrite 才会写 Library/XYBridge 下的索引缓存。scope=scene 检查当前场景（需要 Unity 开着）；scope=project 检查工程资产（GUID 重复 / asmdef 断裂 / 悬空引用），可离线运行。",
    "inputSchema": {"type": "object", "additionalProperties": False, "properties": {
        "scope": {"type": "string", "enum": ["scene", "project"], "default": "scene"},
        "projectPath": {"type": "string", "description": "scope=project 时体检哪个工程（根目录）。不填则用当前绑定的 Unity 工程"},
        "rulePack": {"type": "string", "description": "只跑某个规则包，如 unity-core"},
        "rulePackPath": {"type": "string", "description": "额外加载一个 rules.json（本地试验用）"},
        "ruleIds": {"type": "array", "items": {"type": "string"}, "maxItems": 50,
                    "description": "只跑指定规则 id"},
        "offline": {"type": "boolean", "description": "project only: no Editor discovery, no global rule fallback; provide projectPath"},
        "indexPersistence": {"type": "string", "enum": ["memory", "readOnly", "readWrite"], "default": "memory",
            "description": "仅 project。memory 不访问磁盘索引，readOnly 只读取已有索引，readWrite 允许原子更新 Library/XYBridge/audit-index-v1.json。只缓存 .meta 的版本指纹和 GUID，续扫游标不跨进程。"},
        "modulePath": {"type": "string", "description": "project-relative Assets folder; prioritize this module and discovered dependencies"},
        "dependencyPaths": {"type": "array", "items": {"type": "string"}, "maxItems": 64},
        "optionalDependencyGuids": {"type": "array", "items": {"type": "string"}, "maxItems": 64,
            "description": "调用方明确声明可选的 32 位十六进制资源 GUID。仅标记影响依据，保留所有告警。续扫需保持一致。"},
        "scanBudgetBytes": {"type": "integer", "minimum": 1, "maximum": 67108864, "default": 67108864},
        "continuation": {"type": "string", "description": "一次性续扫；每页重新比对文件清单、包和编译图，复用未变索引。查看 indexCache 与 scanProgress，变更后需从首页重启。"},
        "reviewReferences": {"type": "boolean", "default": False,
            "description": "project 资产页仍首查 60 个位置。启用后保留本页未解析及歧义引用供单独续查。资产续页须保持开启。"},
        "referenceContinuation": {"type": "string",
            "description": "传 nextReferenceContinuation 单独续查引用，不与 continuation 混用。保持同工程、模块、依赖和在线状态。单次最多 240 位置、60 个新 GUID 和 60 个材质属性。"},
        "sceneContinuation": {"type": "string", "description": "use nextSceneContinuation for the same unchanged hierarchy"},
        "maxObjects": {"type": "integer", "minimum": 1, "maximum": 20000, "default": 2000},
        "maxFindings": {"type": "integer", "minimum": 1, "maximum": 2000, "default": 200}
    }}
})


def validate_arguments(value, schema, path="arguments"):
    kind = schema.get("type")
    valid = {
        "object": isinstance(value, dict), "array": isinstance(value, list),
        "string": isinstance(value, str), "boolean": type(value) is bool,
        "integer": type(value) is int,
        "number": type(value) in (int, float) and math.isfinite(value),
    }
    if kind and not valid.get(kind, False):
        raise ValueError(path + " 类型应为 " + kind)
    if "enum" in schema and value not in schema["enum"]:
        raise ValueError(path + " 不在允许值中")
    if isinstance(value, dict):
        props = schema.get("properties", {})
        for key in schema.get("required", []):
            if key not in value: raise ValueError(path + " 缺少 " + key)
        for key, item in value.items():
            if key not in props:
                if schema.get("additionalProperties") is False: raise ValueError(path + " 未知参数 " + key)
            else:
                validate_arguments(item, props[key], path + "." + key)
    elif isinstance(value, list):
        if not schema.get("minItems", 0) <= len(value) <= schema.get("maxItems", len(value)):
            raise ValueError(path + " 数量超出范围")
        for index, item in enumerate(value):
            validate_arguments(item, schema.get("items", {}), path + "." + str(index))
    elif type(value) in (int, float):
        if not math.isfinite(value) or value < schema.get("minimum", -math.inf) or value > schema.get("maximum", math.inf):
            raise ValueError(path + " 数值超出范围")


def json_equal(actual, expected):
    if type(actual) in (int, float) and type(expected) in (int, float):
        return actual == expected
    if type(actual) is not type(expected):
        return False
    if isinstance(actual, dict):
        return actual.keys() == expected.keys() and all(json_equal(actual[k], expected[k]) for k in actual)
    if isinstance(actual, list):
        return len(actual) == len(expected) and all(json_equal(a, b) for a, b in zip(actual, expected))
    return actual == expected


# Semantic plans are retained in this stdio session only; the Editor owns immutable baseline rows.
_BATCH_TICKETS = {}
_BATCH_TICKET_LOCK = threading.RLock()


def _batch_status(count, status, message, unknown=False):
    return json.dumps({"ok": False, "error": message, "outcomeUnknown": unknown, "retryable": False,
                       "writeAttempts": None if unknown else 0,
                       "results": [{"index": i, "status": status} for i in range(count)]}, ensure_ascii=False)


def _semantic_batch(args, steps, mode):
    if mode == "execute":
        if "steps" in args or not args.get("planId") or args.get("dry_run") is True:
            raise ValueError("execute 只接受已核对的 planId；不接受替换步骤或 dry_run=true")
        with _BATCH_TICKET_LOCK:
            rec = _BATCH_TICKETS.pop(args["planId"], None)
        if rec is None:
            raise ValueError("未知、已消费或其他 MCP 会话的 planId，请重新预检；不重放")
        snapshot, count, expiry = rec
        sent = False
        try:
            if time.monotonic() >= expiry or binding_snapshot() != snapshot:
                return _batch_status(count, "notExecuted", "原计划过期或工程、连接会话已改变")
            with binding_scope(snapshot):
                sent = True
                reply = UP.call("batch_apply", json.dumps({"planId": args["planId"]}), timeout_s=120)
                if not reply.get("ok"):
                    # Absence of a positive ACK is not evidence of a rollback.
                    unknown = reply.get("outcomeUnknown") is not False
                    return _batch_status(count, "unknown" if unknown else "notExecuted",
                                         reply.get("error", "未取得提交回执"), unknown)
                data = json.loads(reply["message"])
                if (isinstance(data, dict) and data.get("ok") is False and data.get("writeAttempts") == 0
                        and data.get("results") == [] and _norm(data.get("projectPath")) == _norm(snapshot["projectPath"])
                        and data.get("editorSessionId") == snapshot["editorSessionId"]):
                    return _batch_status(count, "notExecuted", data.get("error") or "Editor 未执行计划")
                if (not isinstance(data, dict) or _norm(data.get("projectPath")) != _norm(snapshot["projectPath"])
                        or data.get("editorSessionId") != snapshot["editorSessionId"]
                        or not isinstance(data.get("results"), list) or len(data["results"]) != count):
                    return _batch_status(count, "unknown", "提交回执不完整或身份不符；先读回，禁止自动重放", True)
                for i, item in enumerate(data["results"]):
                    if (not isinstance(item, dict) or item.get("index") != i or item.get("status")
                            not in ("verified", "failed", "notExecuted", "unknown")):
                        return _batch_status(count, "unknown", "回执状态不可核实", True)
                if (type(data.get("ok")) is not bool or (data["ok"] and
                        any(x["status"] != "verified" for x in data["results"]))):
                    return _batch_status(count, "unknown", "回执结论与逐项状态不一致", True)
                data["mode"] = "execute"
                return json.dumps(data, ensure_ascii=False)
        except Exception as e:
            return _batch_status(count, "unknown" if sent else "notExecuted", str(e), sent)
    if "planId" in args or args.get("dry_run") is False:
        raise ValueError("semantic 仅读取，不接受 planId 或 dry_run=false")
    unsupported = [i for i, step in enumerate(steps) if step["tool"] != "unity_set_property" or "expect" in step]
    if unsupported:
        return json.dumps({"ok": False, "mode": "semantic", "writeAttempts": 0,
                           "error": "未支持的语义步骤或 expect（不降级执行）",
                           "results": [{"index": i, "status": "failed" if i in unsupported else "notExecuted"}
                                       for i in range(len(steps))]}, ensure_ascii=False)
    snapshot = binding_snapshot()
    with binding_scope(snapshot):
        reply = _unity_call("batch_plan", json.dumps({"specs": [s["arguments"]["spec"] for s in steps]},
                                                    ensure_ascii=False), timeout_s=120)
        data = json.loads(reply["message"])
        if not isinstance(data, dict) or data.get("ok") is not True:
            return json.dumps(data, ensure_ascii=False)
        if (not isinstance(data.get("planId"), str) or not re.fullmatch(r"[a-fA-F0-9]{32}", data["planId"])
                or _norm(data.get("projectPath")) != _norm(snapshot["projectPath"])
                or data.get("editorSessionId") != snapshot["editorSessionId"]
                or not isinstance(data.get("results"), list) or len(data["results"]) != len(steps)):
            raise ValueError("无法确认计划、目标数量或 Editor 身份")
        if data.get("writeAttempts") != 0 or not all(
                isinstance(x, dict) and x.get("index") == i and x.get("status") == "notExecuted"
                and x.get("objectId") and x.get("componentId") and x.get("property")
                and "oldValue" in x and "newValue" in x for i, x in enumerate(data["results"])):
            raise ValueError("预检回执缺少可核对的目标、旧值、新值或零写入证明")
        with _BATCH_TICKET_LOCK:
            now = time.monotonic()
            for k in [k for k,v in _BATCH_TICKETS.items() if v[2] <= now]: del _BATCH_TICKETS[k]
            if len(_BATCH_TICKETS) >= 32: raise ValueError("有效计划数已满；请等待过期")
            _BATCH_TICKETS[data["planId"]] = (dict(snapshot), len(steps), now + 295)
        data.update(mode="semantic", dryRun=True, executedSteps=0)
        return json.dumps(data, ensure_ascii=False)



def run_batch(args):
    definitions = {t["name"]: t for t in TOOLS}
    validate_arguments(args, definitions["unity_batch"]["inputSchema"])
    mode = args.get("mode")
    if mode == "execute":
        return _semantic_batch(args, None, mode)
    if "steps" not in args or "planId" in args:
        raise ValueError("校验需要 steps；planId 仅用于 execute")
    for i, step in enumerate(args["steps"]):
        if step["tool"] not in definitions: raise ValueError("步骤工具未在当前分组启用: " + step["tool"])
        schema = dict(definitions[step["tool"]]["inputSchema"], additionalProperties=False)
        validate_arguments(step["arguments"], schema, "steps." + str(i) + ".arguments")
    if mode == "semantic":
        return _semantic_batch(args, args["steps"], mode)
    if mode == "schemaOnly" and args.get("dry_run") is False:
        raise ValueError("schemaOnly 与 dry_run=false 冲突")
    if args.get("dry_run", True):
        return json.dumps({"ok": True, "dryRun": True, "mode": "schemaOnly", "validatedSteps": len(args["steps"]), "executedSteps": 0})
    if any(step["tool"] == "unity_set_property" for step in args["steps"]):
        return _batch_status(len(args["steps"]), "notExecuted", "写操作请先使用 mode=semantic 获取 planId，再 mode=execute；混合批次不会降级")
    snapshot = binding_snapshot()
    with binding_scope(snapshot):
        return _run_bound_batch(args, snapshot["projectPath"])


def _run_bound_batch(args, project):
    results = []
    deadline = time.monotonic() + 120
    for i, step in enumerate(args["steps"]):
        if time.monotonic() >= deadline:
            return json.dumps({"ok": False, "error": "批处理达到时间上限，剩余步骤未执行", "projectPath": project, "results": results, "executedSteps": len(results)}, ensure_ascii=False)
        result = handle(step["tool"], step["arguments"])
        try: data = json.loads(result)
        except ValueError: data = str(result)
        item = {"index": i, "tool": step["tool"], "ok": not result.is_error, "result": data}
        if isinstance(data, dict) and data.get("pending"):
            item.update(ok=False, error="操作尚未完成，后续步骤未执行")
        if item["ok"] and "expect" in step:
            try:
                actual = data
                for segment in step["expect"]["path"].split(".") if step["expect"]["path"] else []:
                    actual = actual[int(segment)] if isinstance(actual, list) else actual[segment]
                # JSON bool 与 number 不视为相等。
                item["verified"] = json_equal(actual, step["expect"]["equals"])
                if not item["verified"]: item.update(ok=False, error="验证结果与期望不符", actual=actual)
            except (KeyError, IndexError, TypeError, ValueError):
                item.update(ok=False, verified=False, error="验证路径不存在或不可读取")
        results.append(item)
        if not item["ok"]: break
    return json.dumps({"ok": len(results) == len(args["steps"]) and all(r["ok"] for r in results),
                       "dryRun": False, "projectPath": project, "executedSteps": len(results),
                       "totalSteps": len(args["steps"]), "results": results}, ensure_ascii=False)


# ═══════════════ 体检器：Unity 采事实，这里按规则包求值 ═══════════════
#  分工刻意如此：Unity 侧（AuditService）只返回「看到什么」，不返回「哪里错了」。
#  规则是数据（Agent~/rules/<pack>/rules.json），加规则不用重编译 Unity 程序集。

AUDIT_OPS = {
    "equals": lambda a, b: json_equal(a, b),
    "notEquals": lambda a, b: not json_equal(a, b),
    "gt": lambda a, b: type(a) in (int, float) and a > b,
    "gte": lambda a, b: type(a) in (int, float) and a >= b,
    "lt": lambda a, b: type(a) in (int, float) and a < b,
    "lte": lambda a, b: type(a) in (int, float) and a <= b,
    "in": lambda a, b: a in b,
    "exists": lambda a, b: (a is not None) == bool(b),
}


def _fact_get(obj, path):
    """按点路径取值，数组用下标（与 unity_batch 的 expect.path 同一套写法）。"""
    value = obj
    for segment in (path.split(".") if path else []):
        value = value[int(segment)] if isinstance(value, list) else value[segment]
    return value


def _rule_match(rule, obj):
    """返回 (是否命中, 命中的事实值)。规则条件之间是 AND。"""
    actual = {}
    for condition in rule.get("when") or []:
        fact = condition.get("fact", "")
        try:
            value = _fact_get(obj, fact)
        except (KeyError, IndexError, TypeError):
            return False, None
        op = next((k for k in condition if k != "fact"), None)
        if op not in AUDIT_OPS:
            raise ValueError("规则 %s 的条件算子无法识别: %s" % (rule.get("id"), op))
        if not AUDIT_OPS[op](value, condition[op]):
            return False, None
        actual[fact] = value
    return True, actual


# ═══════════════ project 作用域：本地文件事实（不需要 Unity）═══════════════
#  分工再细化一层：
#    · scope=scene   —— 必须问 Unity（运行时状态：对象树、组件、missing script）
#    · scope=project —— 纯文件内容（.meta 的 GUID、.asmdef 的引用、资产里写死的 GUID）
#  工程资产事实不需要打开编辑器，也不需要桥接：直接读文件更快，还能在 CI 里跑。

_SCAN_EXTS = (
    ".unity", ".prefab", ".mat", ".asset", ".controller", ".anim",
    ".overrideController", ".physicMaterial", ".renderTexture",
)
_SCAN_BYTE_LIMIT = 64 * 1024 * 1024
_MAX_DANGLING = 200
_GUID_LINE = re.compile(r"^guid:\s*([0-9a-fA-F]{32})\s*$")
_GUID_REF = re.compile(r"guid:\s*([0-9a-fA-F]{32})")
_YAML_KEY = re.compile(r"^([A-Za-z_][A-Za-z0-9_.]*):")


def _walk_files(root, exts):
    for dirpath, _dirnames, filenames in os.walk(root):
        for name in filenames:
            if name.endswith(exts):
                yield os.path.join(dirpath, name)


def _rel(root, path):
    return os.path.relpath(path, root).replace("\\", "/")


def _read_meta_guid(path):
    """guid 一定在 .meta 最前面几行，只读开头，不整文件读入。"""
    try:
        with open(path, encoding="utf-8", errors="ignore") as stream:
            for _ in range(8):
                line = stream.readline()
                if not line:
                    break
                if line.startswith("guid:"):
                    return line[5:].strip()
    except OSError:
        return None
    return None


def _is_builtin_guid(guid):
    """Unity 内置资源（default resources / builtin extra）的 GUID 前 16 位全 0。"""
    return guid.startswith("0000000000000000")


# All offline decisions are tied to this project's Assets and locked package roots.
# A miss in either a package cache or a platform-specific compiler list is not
# proof that a reference is broken. Keep candidates + provenance for triage.
_AUDIT_CACHE = {}          # small package manifests and lock files only
_AUDIT_INDEXES = {}        # project -> file revisions, parsed metadata and aggregate maps
_AUDIT_INDEX_LIMIT = 200000  # maximum retained filesystem entries per project
_AUDIT_DISK_LIMIT = 24 * 1024 * 1024
_AUDIT_CURSORS = {}        # continuation -> exact inventory + streaming position
_AUDIT_SAMPLE = 60
_AUDIT_REFERENCE_CURSORS = {}
_AUDIT_REFERENCE_TTL = 1800
_AUDIT_REFERENCE_TARGET = 8192  # pause after the current bounded input chunk
_AUDIT_REFERENCE_DETAILS = 240
_AUDIT_MAX_LINE = 256 * 1024
_AUDIT_TEX_ENV = re.compile(r"^    - ([a-zA-Z_][a-zA-Z_0-9]{0,255}):\s*$")


def _audit_put(cache, key, value, limit):
    cache.pop(key, None)
    while len(cache) >= limit:
        del cache[next(iter(cache))]
    cache[key] = value


def _audit_clean_path(path):
    return os.path.normcase(os.path.realpath(path))


def _audit_inside(path, root):
    try:
        return os.path.commonpath([_audit_clean_path(path), _audit_clean_path(root)]) == _audit_clean_path(root)
    except ValueError:
        return False


def _audit_inventory(root, base, errors):
    # Do not trust directory mtimes for edits. scandir gets file revisions from
    # the directory enumeration itself on Windows. Keep paths project-relative
    # and skip links/junctions, including links used as .meta targets.
    import stat
    entries = {}
    if not _audit_inside(base, root):
        errors.append(("directory", _rel(root, base), "outside project"))
        return entries
    pending = [(base, _rel(root, base))]
    while pending:
        folder, prefix = pending.pop()
        try:
            with os.scandir(folder) as children:
                for item in children:
                    if item.name.startswith(".") or item.name.endswith("~"):
                        continue
                    rel = prefix + "/" + item.name
                    try:
                        st = item.stat(follow_symlinks=False)
                    except OSError as ex:
                        errors.append(("directory", rel, str(ex)))
                        continue
                    if getattr(st, "st_file_attributes", 0) & stat.FILE_ATTRIBUTE_REPARSE_POINT:
                        continue
                    if stat.S_ISDIR(st.st_mode):
                        entries[rel] = None  # a folder also owns a .meta
                        pending.append((item.path, rel))
                    elif stat.S_ISREG(st.st_mode):
                        entries[rel] = _audit_revision(st)
        except OSError as ex:
            errors.append(("directory", prefix, str(ex)))
    return entries


def _audit_revision(st):
    return (st.st_size, st.st_mtime_ns, st.st_ctime_ns)


def _audit_stat(path):
    return _audit_revision(os.stat(path))


def _audit_reference_lines(text):
    # Parse top-level JSON member boundaries with the standard decoder. String
    # searching alone confuses duplicate values or "references" in comments/data.
    decoder = json.JSONDecoder()
    white = re.compile(r"[ \t\r\n]*").match
    i = white(text, 0).end() + 1
    lines = []
    while i < len(text):
        i = white(text, i).end()
        if i >= len(text) or text[i] == "}":
            break
        key, end = decoder.raw_decode(text, i)
        pos = white(text, white(text, end).end() + 1).end()
        if key == "references" and text[pos:pos+1] == "[":
            lines = []
            j = white(text, pos + 1).end()
            # Count newlines incrementally, rather than rescanning the full file per reference.
            line = text.count("\n", 0, j) + 1
            while text[j:j+1] not in ("]", ""):
                lines.append(line)
                _, end = decoder.raw_decode(text, j)
                k = white(text, end).end()
                if text[k:k+1] != ",":
                    break
                k = white(text, k+1).end()
                line += text.count("\n", j, k)
                j = k
        _, end = decoder.raw_decode(text, pos)
        i = white(text, end).end()
        if text[i:i+1] != ",":
            break
        i += 1
    return lines


def _audit_cached(path, kind, stats):
    key = (_audit_clean_path(path), kind)
    state = _audit_stat(path)
    cached = _AUDIT_CACHE.get(key)
    if cached and cached[0] == state:
        stats["cacheHits"] += 1
        return cached[1]
    stats["cacheMisses"] += 1
    value = _audit_read_metadata(path, kind, state)
    _audit_put(_AUDIT_CACHE, key, (state, value), 512)
    return value


def _audit_read_metadata(path, kind, state):
    if state[0] > 4 * 1024 * 1024 and kind != "meta":
        raise ValueError("metadata >4 MiB")
    with open(path, "rb") as stream:
        if kind == "meta":
            text = stream.read(4096).decode("utf-8-sig", errors="strict")
            match = re.search(r"(?m)^guid:[ \t]*([0-9a-fA-F]{32})[ \t\r]*$", text)
            if not match:
                raise ValueError("missing/invalid guid")
            value = match.group(1).lower()
        else:
            text = stream.read().decode("utf-8-sig")
            value = json.loads(text)
            if not isinstance(value, dict):
                raise ValueError("expected an object")
            if kind == "asmdef":
                value = dict(value, _auditLines=_audit_reference_lines(text))
        if _audit_revision(os.fstat(stream.fileno())) != state:
            raise ValueError("metadata changed during index read")
    return value


def _audit_editor(root, args):
    # An offline request never discovers/cleans instance descriptors. Even auto
    # mode uses only an already bound same-project TCP instance; no implicit B.
    inst = getattr(UP, "instance", None)
    if args.get("offline") or not inst or _audit_clean_path(inst.get("projectPath") or ".") != _audit_clean_path(root):
        return None
    try:
        result = UP.call("audit_module", json.dumps({"scope": "assemblyIndex", "projectPath": root}), timeout_s=12)
        data = json.loads(result.get("message", "")) if result.get("ok") else {}
        if (data.get("scope") == "assemblyIndex" and data.get("stable") is True and
                data.get("projectPath") and _audit_clean_path(data["projectPath"]) == _audit_clean_path(root)):
            return data
    except (OSError, ValueError, TypeError, AttributeError):
        pass
    return None


def _audit_package_roots(root, editor, stats, errors, revisions):
    # Never enumerate unrelated versions in Library/PackageCache. Only exact
    # package.json identity + lock version is evidence. External paths are not
    # opened; the Editor may still attest their compiled assembly identities.
    packages = os.path.join(root, "Packages")
    cache = os.path.join(root, "Library", "PackageCache")
    roots, missing = [], []
    lock = os.path.join(packages, "packages-lock.json")
    for path in (lock, os.path.join(packages, "manifest.json")):
        try:
            if os.path.isfile(path) and _audit_inside(path, root):
                revisions[_rel(root, path)] = _audit_stat(path)
        except OSError as ex:
            errors.append(("package-record", _rel(root, path), str(ex)))
    locked = {}
    if _rel(root, lock) in revisions:
        try:
            locked = _audit_cached(lock, "json", stats)["dependencies"]
            if not isinstance(locked, dict):
                raise ValueError("dependencies")
        except (OSError, KeyError, ValueError) as ex:
            errors.append(("packages-lock", _rel(root, lock), str(ex)))
            locked = {}
    allowed = {p.get("name"): p for p in (editor or {}).get("packages", []) if isinstance(p, dict)}
    for name in sorted(set(locked) | set(allowed)):
        if not isinstance(name, str) or not re.fullmatch(r"[A-Za-z0-9][A-Za-z0-9_.-]*", name):
            errors.append(("package-record", str(name), "invalid package name"))
            continue
        record = locked.get(name) or {}
        version = record.get("version") if isinstance(record, dict) else ""
        candidates = []
        live = (allowed.get(name) or {}).get("resolvedPath")
        if live and (_audit_inside(live, packages) or _audit_inside(live, cache)):
            candidates.append((live, "Editor.UPM", None))
        if isinstance(version, str):
            if version.startswith("file:"):
                # Only embedded/local package directories contained in Packages.
                local = os.path.join(packages, version[5:])
                if _audit_inside(local, packages):
                    candidates.append((local, "packages-lock.local", None))
            elif re.fullmatch(r"[a-zA-Z0-9.\-+]+", version):
                candidates.append((os.path.join(cache, name + "@" + version), "packages-lock.cache", version))
        found = False
        for folder, source, expected in candidates:
            manifest = os.path.join(folder, "package.json")
            if (not _audit_inside(manifest, root) or not os.path.isfile(manifest)
                    or not (_audit_inside(manifest, cache) or _audit_inside(manifest, packages))):
                continue
            try:
                revisions[_rel(root, manifest)] = _audit_stat(manifest)
                identity = _audit_cached(manifest, "json", stats)
            except (ValueError, OSError) as ex:
                errors.append(("package-record", _rel(root, manifest), str(ex)))
                continue
            if identity.get("name") == name and (not expected or identity.get("version") == expected):
                roots.append((folder, source + ":" + name + "@" + str(identity.get("version", "?"))))
                found = True
                break
        if not found:
            missing.append(name)
    return roots, missing


def _audit_priority_paths(root, args):
    def asset_path(value):
        raw = value.replace("\\", "/").rstrip("/")
        path = os.path.join(root, raw)
        if (not raw or not (raw == "Assets" or raw.startswith("Assets/")) or ".." in raw.split("/") or
                not _audit_inside(path, os.path.join(root, "Assets"))):
            raise ValueError("modulePath/dependencyPaths must be project-relative Assets paths")
        return raw
    module = asset_path(args["modulePath"]) if args.get("modulePath") else ""
    return module, tuple(asset_path(p) for p in args.get("dependencyPaths", []))


def _audit_under(path, prefix):
    return bool(prefix) and (path == prefix or path.startswith(prefix + "/"))


def _audit_cache_location(root, create=False):
    """Only a regular, private file beneath two real project directories."""
    import stat
    folder = os.path.realpath(root)
    for part in ("Library", "XYBridge"):
        folder = os.path.join(folder, part)
        if create:
            try:
                os.mkdir(folder, 0o700)
            except FileExistsError:
                pass
        info = os.lstat(folder)
        if (not stat.S_ISDIR(info.st_mode) or getattr(info, "st_file_attributes", 0) & stat.FILE_ATTRIBUTE_REPARSE_POINT
                or not _audit_inside(folder, root)):
            raise OSError("unsafe index directory")
    path = os.path.join(folder, "audit-index-v1.json")
    try:
        info = os.lstat(path)
    except FileNotFoundError:
        return path, None
    if (not stat.S_ISREG(info.st_mode) or info.st_nlink != 1
            or getattr(info, "st_file_attributes", 0) & stat.FILE_ATTRIBUTE_REPARSE_POINT):
        raise OSError("unsafe index file")
    return path, _audit_revision(info)


def _audit_fingerprint(text):
    return hashlib.sha256(text.encode("utf-8", "surrogatepass")).hexdigest()


def _audit_payload(project, entries):
    return json.dumps([1, project, entries], sort_keys=True, separators=(",", ":")).encode("ascii")


def _audit_load_disk(root, project, stats):
    # The checksum detects damage, not authorship. No path, code, assembly
    # metadata, Editor evidence or continuation is ever taken from the cache.
    try:
        path, stamp = _audit_cache_location(root)
        if stamp is None:
            raise FileNotFoundError()
        if stamp[0] > _AUDIT_DISK_LIMIT:
            raise ValueError("index too large")
        with open(path, "rb") as stream:
            raw = stream.read(_AUDIT_DISK_LIMIT + 1)
        if len(raw) != stamp[0]:
            raise ValueError("index size changed")
        data = json.loads(raw.decode("ascii"))
        if (not isinstance(data, dict) or type(data.get("version")) is not int or data["version"] != 1
                or data.get("project") != project or not isinstance(data.get("entries"), dict)):
            raise ValueError("project or format mismatch")
        entries = data["entries"]
        if (len(entries) > _AUDIT_INDEX_LIMIT
                or any(not re.fullmatch("[a-f0-9]{64}", k) or not isinstance(v, str)
                       or not re.fullmatch("[a-f0-9]{32}", v) for k, v in entries.items())
                or data.get("checksum") != hashlib.sha256(_audit_payload(project, entries)).hexdigest()):
            raise ValueError("invalid index")
        stats.update(diskRead="loaded", diskEntries=len(entries), diskBytes=len(raw))
        return entries
    except FileNotFoundError:
        stats["diskRead"] = "missing"
    except OSError:
        stats["diskRead"] = "unavailable"
    except (ValueError, RecursionError):
        stats["diskRead"] = "invalid"
    return {}


def _audit_save_disk(root, project, current, stats, loaded=None):
    if stats["indexPersistence"] != "readWrite" or not current["complete"]:
        return
    import tempfile
    try:
        path, stamp = _audit_cache_location(root, create=True)
        if stamp and stamp == current.get("diskStamp"):
            stats.update(diskWrite="unchanged", diskBytes=stamp[0], diskEntries=current["diskEntries"])
            return
        entries = {_audit_fingerprint(repr((rel, state))): guid
                   for rel, (state, guid) in current["parsed"].items() if rel.lower().endswith(".meta")}
        if stamp and stats["diskRead"] == "loaded" and entries == loaded:
            stats["diskWrite"] = "unchanged"
        else:
            checksum = hashlib.sha256(_audit_payload(project, entries)).hexdigest()
            raw = json.dumps(dict(version=1, project=project, checksum=checksum, entries=entries),
                             separators=(",", ":")).encode("ascii")
            if len(raw) > _AUDIT_DISK_LIMIT:
                stats["diskWrite"] = "oversize"
                return
            temporary = None
            try:
                with tempfile.NamedTemporaryFile(dir=os.path.dirname(path), prefix=".audit-", delete=False) as stream:
                    temporary = stream.name
                    stream.write(raw)
                    stream.flush()
                    os.fsync(stream.fileno())
                # Verify the destination again before replacing the old file.
                if _audit_cache_location(root) != (path, stamp):
                    raise OSError("cache destination changed")
                os.replace(temporary, path)
                temporary = None
            finally:
                if temporary:
                    os.unlink(temporary)
            stamp = _audit_stat(path)
            stats.update(diskWrite="saved", diskBytes=len(raw), diskEntries=len(entries))
        current.update(diskStamp=stamp, diskEntries=len(entries))
    except OSError:
        stats["diskWrite"] = "unavailable"


def _audit_collect_index(root, editor, stats, errors, persistence="memory"):
    started = time.perf_counter()
    key = _audit_clean_path(root)
    project = _audit_fingerprint(key)
    stats.update(indexPersistence=persistence, diskRead="off" if persistence == "memory" else "memory",
                 diskWrite="skipped" if persistence == "readWrite" else "off", diskHits=0, diskEntries=0, diskBytes=0)
    previous = _AUDIT_INDEXES.get(key, {})
    manifests = {}
    roots, unavailable = _audit_package_roots(root, editor, stats, errors, manifests)
    trees = {source: _audit_inventory(root, base, errors)
             for base, source in [(os.path.join(root, "Assets"), "Assets")] + roots}
    inventory = (trees, manifests, unavailable)
    size = sum(map(len, trees.values()))
    reads_before = stats["cacheMisses"]
    stats.update(inventoryEntries=size, indexReused=False, indexRetained=False,
                 validation="scandir paths, size, mtime_ns, ctime_ns; package manifests and Editor identities",
                 inventoryMs=round((time.perf_counter() - started) * 1000, 2))
    if not errors and previous.get("complete") and inventory == previous["inventory"]:
        stats["cacheHits"] += len(previous["parsed"])
        _audit_save_disk(root, project, previous, stats)
        stats.update(indexReused=True, indexRetained=True, metadataReads=0,
                     indexMs=round((time.perf_counter() - started) * 1000, 2))
        _audit_put(_AUDIT_INDEXES, key, previous, 2)
        return previous["result"]

    # After an edit rebuild the derived maps from unchanged records and the
    # changed files only. Absence from the new inventory removes deleted rows.
    old = previous.get("parsed", {})
    disk = _audit_load_disk(root, project, stats) if persistence != "memory" and not previous else {}
    parsed = {}
    digest = hashlib.sha256()
    digest.update(repr(sorted(manifests.items())).encode("utf-8", "surrogatepass"))
    owners, by_guid, by_name, sources, content = {}, {}, {}, [], []
    meta_seen = asset_metas = asmdef_bytes = 0
    for provenance, tree in sorted(trees.items()):
        digest.update(provenance.encode("utf-8", "surrogatepass"))
        for rel, state in sorted(tree.items()):
            digest.update(repr((rel, state)).encode("utf-8", "surrogatepass"))
            if state is None:
                continue
            ext = os.path.splitext(rel)[1].lower()
            if ext not in (".meta", ".asmdef"):
                if provenance == "Assets" and ext in _AUDIT_EXTS:
                    content.append((rel, state))
                continue
            if ext == ".meta" and provenance == "Assets":
                meta_seen += 1
            if ext == ".asmdef":
                asmdef_bytes += state[0]
            try:
                record = old.get(rel)
                cached_guid = disk.get(_audit_fingerprint(repr((rel, state)))) if ext == ".meta" and disk else None
                if record and record[0] == state:
                    stats["cacheHits"] += 1
                    value = record[1]
                elif cached_guid:
                    stats["cacheHits"] += 1
                    stats["diskHits"] += 1
                    value = cached_guid
                else:
                    stats["cacheMisses"] += 1
                    value = _audit_read_metadata(os.path.join(root, rel), ext[1:], state)
                parsed[rel] = (state, value)
                if ext == ".meta":
                    guid = value
                    # Orphan .meta is valid duplicate-GUID evidence, not an asset/assembly.
                    if rel[:-5] in tree:
                        by_guid.setdefault(guid, []).append({"path": rel[:-5], "source": provenance})
                    if provenance == "Assets":
                        owners.setdefault(guid, []).append(rel)
                        asset_metas += 1
                else:
                    body = value
                    name = body.get("name")
                    references = body.get("references", [])
                    if not isinstance(name, str) or not name or not isinstance(references, list) or not all(isinstance(ref, str) for ref in references):
                        raise ValueError("malformed asmdef name/references")
                    by_name.setdefault(name, []).append({"path": rel, "source": provenance})
                    if provenance == "Assets":
                        sources.append((rel, name, references, body["_auditLines"]))
            except (OSError, ValueError) as ex:
                errors.append((ext, rel, str(ex)))
    result = (owners, by_guid, by_name, sources, content, unavailable, meta_seen, asset_metas, digest.hexdigest())
    if size <= _AUDIT_INDEX_LIMIT and asmdef_bytes <= 32 * 1024 * 1024:
        current = {"inventory": inventory, "parsed": parsed, "complete": not errors, "result": result}
        _audit_save_disk(root, project, current, stats, disk)
        _audit_put(_AUDIT_INDEXES, key, current, 2)
        stats["indexRetained"] = True
    else:
        _AUDIT_INDEXES.pop(key, None)
    stats.update(metadataReads=stats["cacheMisses"] - reads_before,
                 indexMs=round((time.perf_counter() - started) * 1000, 2))
    return result


_AUDIT_EXTS = frozenset(ext.lower() for ext in _SCAN_EXTS)


def _audit_asm_evidence(editor, by_guid, by_name, sources):
    live_names, live_guid = {}, {}
    for item in (editor or {}).get("assemblies", []):
        if not isinstance(item, dict) or not item.get("name"):
            continue
        row = {"path": item.get("path") or "", "source": "Editor.CompilationPipeline"}
        live_names.setdefault(item["name"], []).append(row)
        if item.get("guid"):
            live_guid.setdefault(item["guid"].lower(), []).append(row)
    good_asmdefs = {row["path"] for rows in by_name.values() for row in rows}
    evidence = []
    for rel, name, references, lines in sorted(sources):
        for index, reference in enumerate(references):
            guid = reference[5:].lower() if reference.startswith("GUID:") else None
            offline = (by_guid.get(guid, []) if guid is not None else by_name.get(reference, []))
            online = (live_guid.get(guid, []) if guid is not None else live_names.get(reference, []))
            exact = online or offline
            wrong = guid is not None and offline and not any(x["path"].lower().endswith(".asmdef") for x in offline)
            if len(online) > 1 or (not online and len(offline) > 1):
                status, why, exact = "ambiguous", "multiple exact candidate identities", online or offline
            elif guid is not None and not re.fullmatch(r"[0-9a-f]{32}", guid):
                status, why = "broken", "malformed GUID reference"
            elif wrong and not online:
                status, why = "broken", "GUID resolves to an asset other than .asmdef"
            elif guid is not None and offline and not online and offline[0]["path"] not in good_asmdefs:
                status, why = "unknown", "asmdef target exists but its assembly definition was not verified"
            elif exact:
                status, why = "resolved", "exact assembly name/GUID"
            else:
                status, why = "unknown", "no verified assembly definition for this reference; platform/sample/package visibility may differ"
            evidence.append({"file": rel, "assembly": name, "referenceIndex": index, "reference": reference,
                             "line": lines[index] if index < len(lines) else None,
                             "scope": "this source asmdef only", "samplePath": any(d.lower() == "samples" for d in rel.split("/")[:-1]),
                             "status": status, "reason": why, "candidateCount": len(exact), "candidates": exact[:4]})
    return evidence


def _audit_asset_page(root, args, content, by_guid, signature, scope_paths):
    import heapq
    from collections import deque
    module, deps = scope_paths
    review = args.get("reviewReferences", False)
    budget = int(args.get("scanBudgetBytes", _SCAN_BYTE_LIMIT))
    if not 1 <= budget <= _SCAN_BYTE_LIMIT:
        raise ValueError("scanBudgetBytes out of range")
    table = dict(content)
    cursor = args.get("continuation")
    if cursor:
        state = _AUDIT_CURSORS.get(cursor)
        if not state or state["signature"] != signature:
            raise ValueError("continuation expired or inventory/scope changed; restart without continuation")
        # Single use: callers cannot silently reuse a checkpoint for another page.
        del _AUDIT_CURSORS[cursor]
    else:
        pending = []
        for rel, stat in content:
            tier = 0 if _audit_under(rel, module) else 1 if any(_audit_under(rel, d) for d in deps) else 2
            # Do not let one huge file prevent progress on smaller peers.
            heapq.heappush(pending, (stat[0] > budget, tier, rel))
        state = {"signature": signature, "queue": pending, "promoted": set(), "done": set(),
                 "skippedFiles": [], "skippedReasons": {},
                 "covered": set(), "deferred": deque(), "partials": {}, "active": None, "visitedBytes": 0}
    queue, done, covered = state["queue"], state["done"], state["covered"]
    seen = set()
    start_done, start_covered = len(done), len(covered)
    read_bytes = ref_hits = unknown_count = ambiguous_count = 0
    findings, problems, touched = [], {}, []
    def issue(code):
        problems[code] = problems.get(code, 0) + 1
        a.setdefault("reasons", set()).add(code)
    def parse_line(line, a):
        nonlocal ref_hits, unknown_count, ambiguous_count
        try:
            text = line.decode("utf-8-sig")
        except UnicodeDecodeError:
            a["gap"] = True
            issue("invalidUtf8Lines")
            return
        if "\x00" in text:
            a["gap"] = True
            issue("binaryLines")
            return
        match = _YAML_KEY.match(text.strip())
        if match:
            a["key"] = match.group(1)
        if text.startswith("--- "):
            a.update(key="", component="", inTextures=False, texture=None)
        elif match and text[:1] and not text[0].isspace():
            a.update(component=match.group(1), inTextures=False, texture=None)
        if a.get("component") == "Material" and a["rel"].lower().endswith(".mat"):
            if text.rstrip() == "    m_TexEnvs:":
                a.update(inTextures=True, texture=None)
            elif a.get("inTextures") and text.strip() and not text.startswith("      "):
                prop = _AUDIT_TEX_ENV.match(text)
                a.update(inTextures=bool(prop), texture=prop.group(1) if prop else None)
        for match in _GUID_REF.finditer(text):
            guid = match.group(1).lower()
            ref_hits += 1
            hits = by_guid.get(guid, [])
            if len(hits) == 1:
                target = hits[0]["path"]
                if (a["rel"] in state["promoted"] or _audit_under(a["rel"], module) or
                        any(_audit_under(a["rel"], d) for d in deps)):
                    if target in table and target not in done and target not in state["promoted"]:
                        heapq.heappush(queue, (table[target][0] > budget, 1, target))
                        state["promoted"].add(target)
                continue
            if _is_builtin_guid(guid):
                continue
            if hits:
                ambiguous_count += 1
            else:
                unknown_count += 1
            if review or len(findings) < _AUDIT_SAMPLE:
                row = {"file": a["rel"], "line": a["line"], "column": match.start(1) + 1,
                       "key": a["key"][:256], "guid": guid,
                       "status": "ambiguous" if hits else "unknown", "source": "asset+locked-package index",
                       "candidateCount": len(hits), "candidates": hits[:4]}
                if len(a["key"]) > 256:
                    row["keyTruncated"] = True
                if review:
                    row["scope"] = _audit_reference_scope(a["rel"], module)
                if a.get("texture") and text.startswith("        m_Texture:"):
                    row["materialProperty"] = a["texture"]
                if (a.get("component"), a["key"]) in {("Animator", "m_Controller"), ("Material", "m_Shader"),
                                                      ("MonoBehaviour", "m_Script")} and text.startswith("  " + a["key"] + ":"):
                    row["serializedBinding"] = a["component"] + "." + a["key"]
                findings.append(row)
    while True:
        a = state["active"]
        if a is None:
            while queue and queue[0][2] in done:
                heapq.heappop(queue)
            while queue and queue[0][2] in state["partials"]:
                heapq.heappop(queue)
            if not queue and not state["deferred"]:
                break
            if read_bytes >= budget or (review and len(findings) >= _AUDIT_REFERENCE_TARGET):
                break
            # Bound carry memory for concurrent long-line chunks (16 x 256 KiB max).
            if queue and len(state["partials"]) < 16:
                rel = heapq.heappop(queue)[2]
                a = {"rel": rel, "offset": 0, "line": 1, "key": "", "carry": b"", "drop": False, "gap": False}
            else:
                rel = state["deferred"].popleft()
                a = state["partials"].pop(rel)
            state["active"] = a
        if read_bytes >= budget or (review and len(findings) >= _AUDIT_REFERENCE_TARGET):
            break
        rel = a["rel"]
        path = os.path.join(root, rel)
        if rel not in seen:
            seen.add(rel)
            if len(touched) < 12:
                touched.append(rel)
        try:
            if _audit_stat(path) != table[rel] or not _audit_inside(path, os.path.join(root, "Assets")):
                raise ValueError("asset changed during scan; restart without continuation")
            with open(path, "rb") as stream:
                stream.seek(a["offset"])
                while a["offset"] < table[rel][0] and read_bytes < budget:
                    chunk = stream.read(min(65536, budget - read_bytes, table[rel][0] - a["offset"]))
                    if not chunk:
                        raise ValueError("asset size changed during scan; restart without continuation")
                    a["offset"] += len(chunk)
                    read_bytes += len(chunk)
                    parts = chunk.split(b"\n")
                    for i, part in enumerate(parts):
                        newline = i < len(parts) - 1
                        if not a["drop"]:
                            if len(a["carry"]) + len(part) > _AUDIT_MAX_LINE:
                                a["drop"], a["carry"], a["gap"] = True, b"", True
                                issue("overlongLines")
                            else:
                                a["carry"] += part
                        if newline:
                            if not a["drop"]:
                                parse_line(a["carry"], a)
                            a["line"] += 1
                            a["carry"], a["drop"] = b"", False
                    # Stop only between chunks, never discard a match from a line already read.
                    # Worst overshoot is one 64 KiB chunk plus a carried line (<= 256 KiB).
                    if review and len(findings) >= _AUDIT_REFERENCE_TARGET:
                        break
            if _audit_stat(path) != table[rel]:
                raise ValueError("asset changed during scan; restart without continuation")
        except OSError:
            a["gap"] = True
            a["offset"] = table[rel][0]
            issue("unreadableFiles")
        if a["offset"] >= table[rel][0]:
            if a["carry"] and not a["drop"]:
                parse_line(a["carry"], a)
            done.add(rel)
            if not a["gap"]:
                covered.add(rel)
            else:
                reasons = sorted(a.get("reasons", ()))
                if len(state["skippedFiles"]) < _AUDIT_SAMPLE:
                    state["skippedFiles"].append({"file": rel, "reasons": reasons})
                for reason in reasons:
                    counts = state["skippedReasons"]
                    counts[reason] = counts.get(reason, 0) + 1
            state["active"] = None
    state["visitedBytes"] += read_bytes
    # Rotate partial files behind untouched peers. Even when *every* file
    # exceeds budget, later files receive a time slice rather than starving.
    last = state["active"] or {}
    if last:
        state["partials"][last["rel"]] = last
        state["deferred"].append(last["rel"])
        state["active"] = None
    more = bool(queue or state["deferred"])
    token = None
    if more:
        token = os.urandom(16).hex()
        _audit_put(_AUDIT_CURSORS, token, state, 24)
    a = last
    return {"totalFiles": len(content), "visitedThisPage": len(seen), "completedThisPage": len(done) - start_done,
            "fullyScannedThisPage": len(covered) - start_covered, "completedThroughPage": len(done), "fullyScannedThroughPage": len(covered),
            "skippedThroughPage": len(done) - len(covered), "bytesThisPage": read_bytes,
            "skippedFilesSample": list(state["skippedFiles"]), "skippedFileReasonCounts": dict(state["skippedReasons"]),
            "skippedFilesTruncated": len(done) - len(covered) > len(state["skippedFiles"]),
            "bytesThroughPage": state["visitedBytes"], "budgetBytes": budget, "hasMore": more,
            "nextContinuation": token, "activeFile": a.get("rel"), "activeOffset": a.get("offset"),
            "modulePath": module or None, "dependencyPaths": list(deps), "touchedSample": touched,
            "directOrTransitiveDependenciesPromoted": len(state["promoted"]),
            "issuesThisPage": problems, "referenceOccurrencesThisPage": ref_hits,
            "unknownOccurrencesThisPage": unknown_count, "ambiguousOccurrencesThisPage": ambiguous_count,
            "referenceSampleThisPage": findings[:_AUDIT_SAMPLE], "sampleTruncated": unknown_count + ambiguous_count > _AUDIT_SAMPLE,
            "referenceLimitReached": bool(review and more and len(findings) >= _AUDIT_REFERENCE_TARGET),
            "_reviewRows": findings if review else None,
            "byteBudgetScope": "serialized asset contents; metadata enumeration/index reads reported separately",
            "resultsScope": "this page only; combine successive pages, never assume missing evidence is clean"}


def _audit_reference_scope(file, module):
    # Classify the owner of the serialized field, not its unknown target.
    parts = file.casefold().split("/")[:-1]
    if any(p in ("sample", "samples", "example", "examples", "demo", "demos") for p in parts):
        return "samples"
    if _audit_under(file, module):
        return "currentModule"
    if parts[:2] == ["assets", "modules"]:
        return "otherModules"
    if parts[:2] == ["assets", "framework"]:
        return "framework"
    return "other"


def _audit_review_identity(root, editor):
    if not editor:
        return None
    inst = UP.instance or {}
    if (UP.binding_blocked or not _same_project(root, inst.get("projectPath"))
            or (UP.project_path and not _same_project(root, UP.project_path))
            or not _same_project(root, editor.get("projectPath"))):
        raise ValueError("audit Editor binding changed; restart for the selected project")
    return (UP.editor_session, UP.generation, inst.get("pid"))


def _audit_verify_assets(root, editor, sample, known=()):
    if not editor or not sample:
        return {}, {}
    ids = sorted({r["guid"] for r in sample if r["status"] == "unknown" and r["guid"] not in known})
    properties = {(r["file"], r["materialProperty"]) for r in sample
                  if r["status"] == "unknown" and r.get("materialProperty")}
    # The same GUID can occur in many different materials. A cached GUID result
    # never substitutes for a declaration check on this file and property.
    if not ids and not properties:
        return {}, {}
    if len(ids) > 60 or len(properties) > 60:
        raise ValueError("assetGuids batch exceeds Editor limit")
    query = {"scope": "assetGuids", "projectPath": root, "guids": ids}
    if properties:
        query["materialProperties"] = [{"file": f, "property": p} for f, p in sorted(properties)]
    try:
        response = UP.call("audit_module", json.dumps(query), timeout_s=12)
        data = json.loads(response.get("message", "")) if response.get("ok") else {}
        if (data.get("scope") == "assetGuids" and data.get("stable") is True
                and _same_project(data.get("projectPath"), root)):
            paths, declarations = {}, {}
            for row in data.get("guidPaths") or []:
                guid = row.get("guid")
                if guid in paths:  # duplicate or conflicting identities are not proof
                    return {}, {}
                if guid in ids and isinstance(row.get("path"), str):
                    paths[guid] = row["path"]
            for row in data.get("materialProperties") or []:
                key = (row.get("file"), row.get("property"))
                if key in declarations:
                    return paths, {}
                if (key in properties and isinstance(row.get("shader"), str) and row["shader"]
                        and type(row.get("hasProperty")) is bool and type(row.get("textureProperty")) is bool
                        and (row["hasProperty"] or not row["textureProperty"])):
                    declarations[key] = row
            return paths, declarations
    except (OSError, ValueError, TypeError, AttributeError, KeyError):
        pass
    return {}, {}


def _audit_impact(row, declarations, optional):
    if row["guid"] in optional:
        return "optional", "调用方声明此 GUID 为可选依赖，未核实运行时降级路径。"
    if row["status"] != "missing":
        return "unconfirmed", "缺少稳定的当前工程 AssetDatabase 证据，或 GUID 有多个候选。"
    prop = declarations.get((row["file"], row.get("materialProperty")))
    if prop:
        row["shaderEvidence"] = prop
        if not prop["hasProperty"]:
            return "suspectedLegacy", "当前 Shader 未声明该纹理属性，疑似历史残留。仍需排查运行时 Shader 切换。"
        if prop["textureProperty"]:
            return "currentBinding", "当前 Shader 声明了此纹理属性。尚未验证运行时渲染。"
    if row.get("serializedBinding"):
        return "currentBinding", "当前序列化组件字段存在此引用。尚未验证组件是否启用或运行时是否覆盖。"
    return "unconfirmed", "已核实 GUID 未解析，缺少判断实际用途的证据。"


def _audit_check_rows(root, editor, rows, known, optional, identity):
    with UP._lock:
        if identity != _audit_review_identity(root, editor):
            raise ValueError("audit Editor session changed before verification")
        confirmed, declarations = _audit_verify_assets(root, editor, rows, known)
        if identity != _audit_review_identity(root, editor):
            raise ValueError("audit Editor session changed during verification")
    for row in rows:
        guid = row["guid"]
        if row["status"] == "unknown":
            # None is the absence of stable evidence. Only an explicit empty path proves a miss.
            path = known.setdefault(guid, confirmed.get(guid))
            if path is not None:
                row.update(source="Editor.AssetDatabase.GUIDToAssetPath",
                           status="resolved" if path else "missing", resolvedPath=path)
        if row["status"] != "resolved":
            row["impact"], row["impactEvidence"] = _audit_impact(row, declarations, optional)


def _audit_reference_counts(rows):
    checked = [r for r in rows if r["status"] in ("missing", "resolved")]
    missing = [r for r in checked if r["status"] == "missing"]
    return {"occurrences": len(rows), "uniqueGuids": len({r["guid"] for r in rows}),
            "files": len({r["file"] for r in rows}), "editorCheckedOccurrences": len(checked),
            "editorCheckedGuids": len({r["guid"] for r in checked}),
            "missingOccurrences": len(missing), "missingGuids": len({r["guid"] for r in missing}),
            "ambiguousOccurrences": sum(r["status"] == "ambiguous" for r in rows),
            "unverifiedOccurrences": sum(r["status"] == "unknown" for r in rows)}


def _audit_reference_batch(root, editor, identity, signature, optional, *, page=None, cursor=None):
    now = time.monotonic()
    for key, value in list(_AUDIT_REFERENCE_CURSORS.items()):
        if now >= value["expires"]:
            _AUDIT_REFERENCE_CURSORS.pop(key, None)
    if cursor:
        state = _AUDIT_REFERENCE_CURSORS.get(cursor)
        if not state or state["signature"] != signature:
            raise ValueError("referenceContinuation expired or project, Editor session, inventory or scope changed")
        del _AUDIT_REFERENCE_CURSORS[cursor]  # one use, independent of the asset scan cursor
    else:
        state = {"signature": signature, "rows": page.pop("_reviewRows"), "offset": 0, "known": {},
                 "assetPageId": os.urandom(12).hex(), "assetCursor": page["nextContinuation"],
                 "hadEarlierAssets": page["bytesThroughPage"] != page["bytesThisPage"],
                 "skippedThroughPage": page["skippedThroughPage"], "hasMoreAssets": page["hasMore"]}
    rows, start, known = state["rows"], state["offset"], state["known"]
    batch, ids, props = [], set(), set()
    limit = _AUDIT_REFERENCE_DETAILS if cursor else _AUDIT_SAMPLE
    for row in rows[start:start + limit]:
        if row["status"] == "unknown":
            if row["guid"] not in known:
                ids.add(row["guid"])
            if row.get("materialProperty"):
                props.add((row["file"], row["materialProperty"]))
            if len(ids) > 60 or len(props) > 60:
                break
        batch.append(row)
    _audit_check_rows(root, editor, batch, known, optional, identity)
    state["offset"] = end = start + len(batch)
    token = None
    if end < len(rows):
        state["expires"] = time.monotonic() + _AUDIT_REFERENCE_TTL
        token = os.urandom(16).hex()
        _audit_put(_AUDIT_REFERENCE_CURSORS, token, state, 8)
    counts = _audit_reference_counts(rows)
    groups = {scope: [] for scope in ("currentModule", "otherModules", "samples", "framework", "other")}
    impacts = dict(currentBinding=0, suspectedLegacy=0, optional=0, unconfirmed=0)
    for row in rows:
        groups[row["scope"]].append(row)
        if "impact" in row:
            impacts[row["impact"]] += 1
    review = {**counts, "assetPageId": state["assetPageId"], "offset": start, "returnedOccurrences": len(batch),
              "visitedOccurrences": end, "remainingOccurrences": len(rows) - end,
              "allOccurrencesVerified": counts["editorCheckedOccurrences"] == len(rows),
              "impactCountsThroughReview": impacts, "byScope": {k: _audit_reference_counts(v) for k, v in groups.items()},
              "skippedThroughPage": state["skippedThroughPage"], "hasMoreAssets": state["hasMoreAssets"],
              "hadEarlierAssets": state["hadEarlierAssets"],
              "skippedVerification": {"ambiguous": counts["ambiguousOccurrences"],
                                      "noStableEditorEvidence": sum(r["status"] == "unknown" for r in rows[:end])},
              "countScope": "仅本资产页未解析及歧义位置。复核进度累计，不可逐页相加。跨资产页或范围按明细 guid 去重，位置按 file、line、column 区分。示例目录优先归类。",
              "detailsSource": "referenceReview.details" if cursor else "scanProgress.referenceSampleThisPage"}
    if cursor:
        review["details"] = batch
    asset_cursor = state["assetCursor"]
    return {"referenceReview": review, "nextReferenceContinuation": token,
            "nextContinuation": asset_cursor if asset_cursor in _AUDIT_CURSORS else None}


def _collect_project_facts(project_root, warnings, args=None, editor=None):
    args = args or {}
    if not os.path.isdir(os.path.join(project_root, "Assets")):
        raise ValueError("不是 Unity 工程（找不到 Assets 目录）: " + project_root)
    errors, stats = [], {"cacheHits": 0, "cacheMisses": 0}
    priorities = _audit_priority_paths(project_root, args)
    optional = {g.lower() for g in args.get("optionalDependencyGuids", [])}
    if any(not re.fullmatch(r"[a-f0-9]{32}", g) for g in optional):
        raise ValueError("optionalDependencyGuids must contain 32 hexadecimal digits per GUID")
    cursor = args.get("referenceContinuation")
    review = args.get("reviewReferences", bool(cursor))
    identity = _audit_review_identity(project_root, editor)
    owners, gids, names, sources, content, missing_packages, meta_count, parsed_meta, revision = _audit_collect_index(
        project_root, editor, stats, errors, args.get("indexPersistence", "memory"))
    # Stable hash includes source identity and file revisions, not cache hit counts.
    # A cursor never carries evidence into a different project/scope/revision.
    snapshot = hashlib.sha256()
    for item in (_audit_clean_path(project_root), priorities, sorted(optional), revision, missing_packages, errors,
                 editor or {}, bool(args.get("offline")), review, identity if review else None):
        snapshot.update(json.dumps(item, sort_keys=True, ensure_ascii=True).encode())
    if cursor:
        result = _audit_reference_batch(project_root, editor, identity, snapshot.hexdigest(), optional, cursor=cursor)
        return {**result, "referenceOnly": True, "projectPath": project_root.replace("\\", "/"),
                "indexCache": stats, "indexIssueCount": len(errors), "unavailablePackageCount": len(missing_packages)}
    duplicates = [{"guid": g, "paths": sorted(paths)[:12], "pathCount": len(paths)}
                  for g, paths in sorted(owners.items()) if len(paths) > 1]
    evidence = _audit_asm_evidence(editor, gids, names, sources)
    grouped = {k: [row for row in evidence if row["status"] == k] for k in ("resolved", "ambiguous", "unknown", "broken")}
    page = _audit_asset_page(project_root, args, content, gids, snapshot.hexdigest(), priorities)
    sample = page["referenceSampleThisPage"]
    review_result = {}
    if review:
        review_result = _audit_reference_batch(project_root, editor, identity, snapshot.hexdigest(), optional, page=page)
    else:
        page.pop("_reviewRows")
        _audit_check_rows(project_root, editor, sample, {}, optional, identity)
    dangling = {}
    impacts = dict(currentBinding=0, suspectedLegacy=0, optional=0, unconfirmed=0)
    for row in sample:
        if row["status"] == "missing":
            dangling.setdefault(row["guid"], []).append({k: row[k] for k in ("file", "line", "key")})
        if "impact" in row:
            impacts[row["impact"]] += 1
    verified = sum(row["status"] in ("resolved", "missing") for row in sample)
    page["unverifiedOccurrencesThisPage"] = page["unknownOccurrencesThisPage"] - verified
    page["editorCheckedOccurrencesThisPage"] = verified
    page["editorCheckedGuidsThisPage"] = len({row["guid"] for row in sample if row["status"] in ("resolved", "missing")})
    page["missingOccurrencesThisPage"] = sum(len(refs) for refs in dangling.values())
    page["impactCountsInSample"] = impacts
    page["impactScope"] = "仅本页未解析或歧义样本，按引用位置计数。字段或 Shader 声明不证明运行时影响，不能据此删除引用。"
    unknown = grouped["unknown"] + grouped["ambiguous"]
    if errors:
        warnings.append("部分索引不可读；详见 indexIssues。")
    if page["referenceLimitReached"]:
        warnings.append("本页已达到引用保留上限，使用 nextContinuation 扫描剩余资产。")
    elif page["hasMore"]:
        warnings.append("本页预算用尽；传 nextContinuation 继续，当前页不是全工程结论。")
    if page["skippedThroughPage"]:
        warnings.append("部分资产未能逐行读取；详见 scanProgress。")
    return {**review_result, "present": True, "projectPath": project_root.replace("\\", "/"),
            "authority": "Editor.CompilationPipeline+UPM/locked files" if editor else "offline:Assets+packages-lock+verified package.json",
            "metaCount": meta_count, "parsedMetaCount": parsed_meta, "parsedGuidCount": len(owners),
            "duplicateGuidCount": len(duplicates), "duplicateGuids": duplicates[:_AUDIT_SAMPLE],
            "asmdefCount": len(sources), "asmdefReferenceCount": len(evidence),
            "brokenAsmdefRefCount": len(grouped["broken"]), "brokenAsmdefRefs": grouped["broken"][:_AUDIT_SAMPLE],
            "resolvedAsmdefRefCount": len(grouped["resolved"]), "ambiguousAsmdefRefCount": len(grouped["ambiguous"]),
            "unknownAsmdefRefCount": len(grouped["unknown"]), "assemblyEvidence": {k: v[:_AUDIT_SAMPLE] for k, v in grouped.items()},
            "scannedAssetCount": page["fullyScannedThisPage"], "danglingRefCount": len(dangling),
            "danglingRefs": [{"guid": g, "refs": v[:12]} for g, v in sorted(dangling.items())],
            "scanProgress": page, "indexCache": stats,
            "unavailablePackageCount": len(missing_packages), "unavailablePackages": missing_packages[:_AUDIT_SAMPLE],
            "indexIssueCount": len(errors), "indexIssues": errors[:_AUDIT_SAMPLE],
            "duplicateIndexPartial": any(k in ("directory", ".meta") and f.startswith("Assets/") for k, f, _ in errors),
            "assemblyIndexPartial": bool(unknown or any(k in ("directory", ".asmdef", ".meta") for k, _, _ in errors)),
            "evidenceTruncated": (len(duplicates) > _AUDIT_SAMPLE or any(len(x["paths"]) < x["pathCount"] for x in duplicates)
                                  or any(len(v) > _AUDIT_SAMPLE for v in grouped.values()) or page["sampleTruncated"]
                                  or any(x["candidateCount"] > len(x["candidates"]) for x in evidence)
                                  or any(x["candidateCount"] > len(x["candidates"]) for x in sample)
                                  or len(errors) > _AUDIT_SAMPLE or len(missing_packages) > _AUDIT_SAMPLE)}


def _project_rule_packs(project_root, warnings, args=None):
    """project 体检不连 Unity，规则包从安装目录或工程内的包里取。"""
    args = args or {}
    roots = [os.path.join(project_root, "Assets", "XYHubTools", "Agent~", "rules"),
             os.path.join(project_root, "Packages", "com.yzj.xyhubtools", "Agent~", "rules")]
    # Project lock wins over stale cache copies; bundled package wins over an old user install.
    try:
        lock = _audit_cached(os.path.join(project_root, "Packages", "packages-lock.json"), "json", {"cacheHits": 0, "cacheMisses": 0})
        version = lock.get("dependencies", {}).get("com.yzj.xyhubtools", {}).get("version", "")
        if isinstance(version, str) and re.fullmatch(r"[A-Za-z0-9.+-]+", version):
            roots.append(os.path.join(project_root, "Library", "PackageCache", "com.yzj.xyhubtools@" + version, "Agent~", "rules"))
    except (OSError, ValueError, AttributeError):
        pass
    roots.append(os.path.join(ROOT, "..", "Agent~", "rules"))
    if not args.get("offline") and not args.get("rulePackPath"):
        roots.append(os.path.join(os.path.expanduser("~"), ".xybridge", "rules"))

    packs, seen = [], set()
    for root in roots:
        if not os.path.isdir(root):
            continue
        for pack_name in sorted(os.listdir(root)):
            file = os.path.join(root, pack_name, "rules.json")
            if pack_name in seen or not os.path.isfile(file):
                continue
            seen.add(pack_name)
            try:
                with open(file, encoding="utf-8") as stream:
                    packs.append({
                        "name": pack_name,
                        "path": file.replace("\\", "/"),
                        "json": stream.read(),
                    })
            except OSError as e:
                warnings.append("读取规则包失败 %s: %s" % (file, e))
    if not packs and not args.get("rulePackPath"):
        warnings.append(
            "未找到规则包：应在 ~/.xybridge/rules/<pack>/rules.json，"
            "或工程内 Packages/com.yzj.xyhubtools/Agent~/rules"
        )
    return packs


def _resolve_project_root(args):
    want = (args.get("projectPath") or "").strip()
    if want:
        root = os.path.realpath(os.path.expanduser(want))
        # 存在就往下走，是不是 Unity 工程交给 _collect_project_facts 判断，
        # 这样能给出「缺 Assets 目录」而不是含糊的「定位不到」
        return root if os.path.isdir(root) else None
    if args.get("offline"):
        return None
    # 没显式给就从当前绑定的 Unity 实例推断（Unity 没开就放弃）
    try:
        bound = bound_project_path()
    except Exception:
        bound = None
    if bound and os.path.isdir(os.path.join(bound, "Assets")):
        return bound
    return None


def _project_facts(args, warnings):
    root = _resolve_project_root(args)
    if not root:
        return None, (
            "无法定位要体检的工程：请显式传 projectPath（工程根目录），"
            "或先让 Unity 打开该工程"
        )
    try:
        project = _collect_project_facts(root, warnings, args, _audit_editor(root, args))
    except ValueError as e:
        return None, str(e)
    if project.get("referenceOnly"):
        return {"scope": "project", "project": project, "warnings": warnings}, None
    return {
        "scope": "project",
        "project": project,
        "rulePacks": _project_rule_packs(root, warnings, args),
        "warnings": warnings,
    }, None


def _scene_facts(args):
    payload = {"scope": "scene"}
    if args.get("sceneContinuation"):
        payload["sceneContinuation"] = args["sceneContinuation"]
    if args.get("maxObjects"):
        payload["maxObjects"] = int(args["maxObjects"])
    response = UP.call("audit_module", json.dumps(payload, ensure_ascii=False), timeout_s=120.0)
    if not response.get("ok"):
        return None, (response.get("error") or response.get("message") or "体检请求失败")
    try:
        return json.loads(response.get("message") or ""), None
    except ValueError as e:
        return None, "Unity 返回的体检事实不是合法 JSON: %s" % e


def _load_rule_packs(facts, args, warnings):
    packs = []
    extra = args.get("rulePackPath")
    if extra:
        try:
            with open(extra, encoding="utf-8") as stream:
                packs.append({"name": os.path.basename(os.path.dirname(extra)) or "custom",
                              "path": extra, "json": stream.read()})
        except OSError as e:
            warnings.append("读取 rulePackPath 失败: %s" % e)
    packs.extend(facts.get("rulePacks") or [])

    # 同名规则包只保留第一个：显式 rulePackPath 覆盖安装目录里的同名包，
    # 否则同一套规则会被求值两遍，命中重复。
    unique, seen = [], set()
    for pack in packs:
        name = pack.get("name")
        if name in seen:
            continue
        seen.add(name)
        unique.append(pack)
    packs = unique

    wanted = args.get("rulePack")
    if wanted:
        packs = [p for p in packs if p.get("name") == wanted]
        if not packs:
            raise ValueError("没有名为 %s 的规则包" % wanted)
    return packs


def run_audit(args):
    """默认只读。仅在显式允许后更新工程的 Library 索引缓存。"""
    scope = args.get("scope") or "scene"
    if scope == "scene" and any(k in args for k in ("modulePath", "dependencyPaths", "optionalDependencyGuids",
                                                   "scanBudgetBytes", "continuation", "offline", "indexPersistence",
                                                   "reviewReferences", "referenceContinuation")):
        raise ValueError("project scan options require scope=project")
    if scope == "project" and "sceneContinuation" in args:
        raise ValueError("sceneContinuation requires scope=scene")
    if "referenceContinuation" in args:
        if ("continuation" in args or not args.get("reviewReferences", True) or
                not re.fullmatch(r"[0-9a-f]{32}", args["referenceContinuation"])):
            return PipelineToolResult(json.dumps({
                "ok": False, "errorCode": "invalidReferenceContinuation",
                "error": "referenceContinuation requires a separate valid review cursor without continuation"
            }), True)
    if scope == "scene":
        facts, error = _scene_facts(args)
    elif scope == "project":
        facts, error = _project_facts(args, [])
    else:
        facts, error = None, "audit scope 只支持 scene / project，收到: " + str(scope)
    if error:
        return PipelineToolResult(
            json.dumps({"ok": False, "error": error}, ensure_ascii=False), True
        )

    warnings = list(facts.get("warnings") or [])
    project = facts.get("project") or {}
    if project.get("referenceOnly"):
        review = project["referenceReview"]
        more = bool(project["nextReferenceContinuation"])
        partial = bool(more or not review["allOccurrencesVerified"] or review["skippedThroughPage"]
                       or review["hasMoreAssets"] or review["hadEarlierAssets"] or project["indexIssueCount"])
        steps = ["仅复核原资产页引用，未追加资产扫描或重新执行规则。按 guid 跨页去重。"]
        if more:
            steps.append("传 nextReferenceContinuation 继续复核本资产页。")
        if project.get("nextContinuation"):
            steps.append("复核后用原资产 nextContinuation 及 reviewReferences=true 继续扫描。")
        return tool_result(json.dumps({**project, "ok": True, "scope": scope, "partial": partial, "truncated": more,
                                       "warnings": warnings, "nextSteps": steps}, ensure_ascii=False))
    try:
        packs = _load_rule_packs(facts, args, warnings)
    except ValueError as e:
        return PipelineToolResult(json.dumps({"ok": False, "error": str(e)}, ensure_ascii=False), True)
    only = set(args.get("ruleIds") or [])
    max_findings = int(args.get("maxFindings") or 200)

    findings, reports, hits, evaluated = [], [], 0, 0
    if not project.get("present"):
        project = {}
    page = project.get("scanProgress", {})
    pack_failed = False
    for pack in packs:
        try:
            body = json.loads(pack["json"])
            rules = body["rules"]
            if not isinstance(rules, list):
                raise ValueError("rules must be a list")
        except (ValueError, KeyError, TypeError) as e:
            warnings.append("规则包 %s 解析失败: %s" % (pack.get("name"), e))
            pack_failed = True
            continue
        for rule in rules:
            rid = rule.get("id")
            if only and rid not in only:
                continue
            kind = rule.get("scope", "object")
            r = {"ruleId": rid, "pack": pack.get("name"), "scope": kind, "evaluated": False,
                 "rangeUnit": "objects" if kind == "object" else "projectFacts", "candidateCount": 0,
                 "checkedCount": 0, "checkedTargets": 0, "missingFacts": 0, "matchedTargets": 0,
                 "status": "skipped", "reason": None}
            reports.append(r)
            if kind == "object" and scope == "scene" and isinstance(facts.get("objects"), list):
                targets = facts["objects"]
                r.update(candidateCount=facts.get("totalObjectCount"), checkedCount=len(targets))
                if not facts.get("truncated") and not args.get("sceneContinuation"):
                    r["candidateCount"] = len(targets)
                incomplete = bool(facts.get("truncated") or args.get("sceneContinuation"))
            elif kind == "project" and project:
                targets = [project]
                r.update(candidateCount=1, checkedCount=1)
                incomplete = False
                if rid == "unity.duplicate-guid":
                    r.update(rangeUnit="Assets .meta files", candidateCount=project["metaCount"], checkedCount=project["parsedMetaCount"])
                    incomplete = project["duplicateIndexPartial"]
                elif rid == "unity.asmdef-broken-ref":
                    n = project["asmdefReferenceCount"]
                    u = project["unknownAsmdefRefCount"] + project["ambiguousAsmdefRefCount"]
                    r.update(rangeUnit="references in parsed Assets .asmdef", candidateCount=n, checkedCount=n-u,
                             examinedCount=n, unknownCount=project["unknownAsmdefRefCount"], ambiguousCount=project["ambiguousAsmdefRefCount"])
                    incomplete = project["assemblyIndexPartial"]
                elif rid == "unity.dangling-reference":
                    r.update(rangeUnit="Assets serialized files", candidateCount=page["totalFiles"],
                             checkedCount=page["fullyScannedThisPage"], checkedBytes=page["bytesThisPage"],
                             fullyScannedThroughPage=page["fullyScannedThroughPage"],
                             unknownCount=page["unverifiedOccurrencesThisPage"], ambiguousCount=page["ambiguousOccurrencesThisPage"])
                    incomplete = bool(page["hasMore"] or args.get("continuation") or page["skippedThroughPage"] or
                                      r["unknownCount"] or r["ambiguousCount"] or project["indexIssueCount"])
            else:
                r["reason"] = "rule scope %s requires matching facts; requested scope=%s" % (kind, scope)
                if rid in only:
                    warnings.append("规则 %s: %s" % (rid, r["reason"]))
                continue
            r.update(evaluated=True, status="partial" if incomplete else "complete",
                     reason="covered subset or unresolved evidence" if incomplete else None)
            evaluated += 1
            for obj in targets:
                try:
                    for condition in rule.get("when") or []:
                        _fact_get(obj, condition.get("fact", ""))
                except (KeyError, IndexError, TypeError, ValueError):
                    r["missingFacts"] += 1
                    r.update(status="partial", reason="condition fact absent from evidence")
                    continue
                r["checkedTargets"] += 1
                hit, actual = _rule_match(rule, obj)
                if not hit:
                    continue
                hits += 1
                r["matchedTargets"] += 1
                if len(findings) >= max_findings:
                    continue
                evidence = {}
                for key in rule.get("evidence") or []:
                    try:
                        evidence[key] = _fact_get(obj, key)
                    except (KeyError, IndexError, TypeError, ValueError):
                        evidence[key] = None
                findings.append({"ruleId": rid, "severity": rule.get("severity", "warning"),
                                 "title": rule.get("title", ""), "pack": pack.get("name"),
                                 "target": {"path": obj.get("path") or obj.get("projectPath") or "project"},
                                 "evidence": evidence, "expected": rule.get("expected"), "actual": actual,
                                 "fixHint": rule.get("fixHint")})
            if kind == "object":
                r["checkedCount"] = r["checkedTargets"]
    unknown_ids = only - {r["ruleId"] for r in reports}
    for rid in sorted(unknown_ids):
        reports.append({"ruleId": rid, "evaluated": False, "status": "skipped", "reason": "ruleId not present in loaded packs"})
    suggestions = []
    if project.get("nextReferenceContinuation"):
        suggestions.append("单独传 nextReferenceContinuation 作为 referenceContinuation，复核本资产页其余位置。资产续扫保留 reviewReferences=true。")
    elif page.get("sampleTruncated"):
        suggestions.append("本页仅复核前 60 处样本。如需全部位置，请从首个资产页开启 reviewReferences=true。")
    if page.get("hasMore"): suggestions.append("Pass nextContinuation with the same project/module/dependencies to continue; this page alone is not the entire project.")
    if facts.get("nextSceneContinuation"): suggestions.append("Pass nextSceneContinuation as sceneContinuation before the hierarchy changes.")
    if project.get("unknownAsmdefRefCount") or page.get("unverifiedOccurrencesThisPage"):
        suggestions.append("Inspect the exact source file/line/reference; bind this project’s stable Editor for compilation/UPM evidence. Do not delete unknown references.")
    if hits > len(findings): suggestions.append("Filter ruleIds or raise maxFindings to inspect omitted hits.")
    if page.get("skippedThroughPage") or project.get("indexIssueCount"):
        suggestions.append("Inspect indexIssues and scanProgress.issuesThisPage for unsupported/unreadable input; do not equate it with a clean scan.")
    cut = bool(hits > len(findings) or facts.get("truncated") or page.get("hasMore") or
               project.get("nextReferenceContinuation") or project.get("evidenceTruncated"))
    if hits > len(findings):
        warnings.append("命中数超过 maxFindings=%d；规则仍全部求值。" % max_findings)
    partial = bool(cut or pack_failed or not evaluated or unknown_ids or
                   any(r["status"] == "partial" or (r["ruleId"] in only and not r["evaluated"]) for r in reports))
    output = {"ok": True, "scope": facts.get("scope"), "scene": facts.get("scene"), "scenePath": facts.get("scenePath"),
              "isPlaying": facts.get("isPlaying"), "objectCount": facts.get("objectCount"), "partial": partial, "truncated": cut,
              "nextContinuation": page.get("nextContinuation"), "nextSceneContinuation": facts.get("nextSceneContinuation") or None,
              "rulePacks": [p.get("name") for p in packs], "rulesEvaluated": evaluated, "ruleCoverage": reports,
              "findingCount": len(findings), "totalMatchingTargets": hits, "findings": findings, "warnings": warnings, "nextSteps": suggestions}
    for key in ("projectPath", "authority", "metaCount", "scannedAssetCount", "duplicateGuidCount", "asmdefCount",
                "brokenAsmdefRefCount", "resolvedAsmdefRefCount", "ambiguousAsmdefRefCount", "unknownAsmdefRefCount",
                "assemblyEvidence", "indexCache", "indexIssues", "indexIssueCount", "unavailablePackages", "unavailablePackageCount",
                "scanProgress", "danglingRefCount", "referenceReview", "nextReferenceContinuation"):
        output[key] = project.get(key)
    return tool_result(json.dumps(output, ensure_ascii=False))


# Shared inventory grammar: mirrored in the bundled read-only inspect_project CLI.
def _xy_inventory_config(text):
    fields = {}
    for match in re.finditer(r"^[ \t]*(Ident|Namespace|ClassName|PoiCode):[ \t]*([^\r\n]*)", text, re.M):
        fields.setdefault(match.group(1), []).append((match.group(2).strip(), 1 + text.count("\n", 0, match.start())))
    return fields


def _xy_inventory_version(text):
    match = re.search(r"^m_EditorVersion:\s*(.+)$", text, re.M)
    return match.group(1).strip() if match else None

# Bounded, read-only module evidence. Do not import or execute a project-supplied inspector.
_CTX_SECTIONS = ("config", "entry", "lifecycle", "asyncRisks", "mounts", "nodes", "resources", "loaders",
                 "dependencies", "reverseImpacts", "crossPointRisks")
_CTX_SERIAL = (".asset", ".prefab", ".unity", ".mat", ".controller", ".anim", ".overridecontroller",
               ".playable", ".rendertexture", ".shadergraph", ".vfx", ".asmdef", ".asmref")
_CTX_GUID = re.compile(r"(?<!\w)guid:\s*([0-9a-fA-F]{32})(?!\w)")
_CTX_CLASS = re.compile(r"\bclass\s+(\w+)(?:\s*<[^>{}\n]+>)?\s*(?::\s*([^\n{]+))?")
_CTX_CSTOKEN = re.compile(r'//[^\n]*|/\*[\s\S]*?(?:\*/|$)|"{3,}[\s\S]*?"{3,}|(?:[$]@|@[$]|@)"(?:""|[^"])*"|[$]?"(?:\\.|[^"\\\n])*"|\'(?:\\.|[^\'\\\n])*\'')
_CTX_LIFE = re.compile(r"\b(?:void|IEnumerator|Task|UniTask|Awaitable|ValueTask)(?:\s*<[^;{}()]+>)?\s+"
                       r"((?:On)?(?:Enter|Exit|Leave|Release|Unload|Load|Init|Initialize)(?:Async)?|"
                       r"Awake|Start|OnEnable|OnDisable|OnDestroy|Dispose|OnApplicationQuit)\s*\(")
_CTX_LOAD = re.compile(r"\b(?:((?:\w+\s*\.\s*)?\w+)\s*\.\s*)?(Load(?:[A-Za-z0-9_]*))\s*(?:<[^<>{};()\n]+>)?\s*\(")
_CTX_CONST = re.compile(r"\bconst\s+(?:string|(?:System\.)?String)\s+(\w+)\s*=")
_CTX_LITERAL = re.compile(r'\s*@?"([^"\\\r\n]{1,240})"\s*')
_CTX_ARG = re.compile(r'\s*((?:\w+\s*\.\s*)?\w+)\s*')
_CTX_MOUNT = re.compile(r"\bAddComponent\s*(?:<\s*([\w.]+)\s*>\s*\(|\(\s*typeof\s*\(\s*([\w.]+)|\()")
_CTX_SCHEMA = {"name": "unity_module_context",
    "description": "只读定位 Unity 模块/点位。默认摘要含源码定位；expand 按 sections 展开。离线证据不等于运行轨迹；不会因业务脚本运行时挂载而报 Prefab 缺失。",
    "inputSchema": {"type":"object", "additionalProperties":False, "required":["projectPath","module"],
      "properties":{"projectPath":{"type":"string","description":"本机 Unity 工程绝对路径"},
        "module":{"type":"string","description":"精确 Assets/... 模块目录、目录名、Ident 或 PoiCode。仅匹配四位数字后缀时只返回候选，需按完整路径重查。"},
        "mode":{"type":"string","enum":["summary","expand"],"default":"summary"},
        "sections":{"type":"array","minItems":1,"maxItems":len(_CTX_SECTIONS),
                    "items":{"type":"string","enum":list(_CTX_SECTIONS)}},
        "limit":{"type":"integer","minimum":1,"maximum":150,"default":40},
        "offset":{"type":"integer","minimum":0,"maximum":5000,"default":0},
        "loaderArguments":{"type":"array","maxItems":32,
            "description":"按方法指定资源键所在实参，从 1 开始。LoadVideo 默认取第 3 个，其余 Load* 默认取第 1 个。方法名可写 LoadAudio、Loader.LoadAudio、Util.Loader.LoadAudio，具体规则优先。",
            "items":{"type":"object","additionalProperties":False,"required":["method","argument"],
                     "properties":{"method":{"type":"string"},"argument":{"type":"integer","minimum":1,"maximum":16}}}},
        "prefabSnapshot":{"type":"string","description":"同工程编辑器中模块内的精确 Assets/...prefab 资产路径。大型 Prefab 自动分页，其余可用 prefabPageSize 开启分页。"},
        "prefabOnly":{"type":"boolean","description":"仅请求快照，跳过工程静态扫描。需提供精确 Assets/... 模块目录和 prefabSnapshot，推荐翻页时使用。"},
        "prefabRoot":{"type":"string","description":"快照子树根，使用返回的 nodePath（含根名）或 indexPath（如 @0/2）。同名路径须用 indexPath。"},
        "prefabComponent":{"type":"string","description":"只返回有该组件的节点，使用精确类型短名或全名。"},
        "prefabIncludeInactive":{"type":"boolean","description":"默认包含未激活节点。false 排除未激活节点及其后代。"},
        "prefabPageSize":{"type":"integer","minimum":1,"maximum":256,"description":"每页最多节点数，默认 128。"},
        "prefabCursor":{"type":"string","description":"上页 nextCursor。保持原筛选和 prefabSince，资产变化或快照过期后须重新读取。"},
        "prefabSince":{"type":"string","description":"同资产同筛选的 snapshotId，按兄弟序号路径返回新增、移除和结构变化。未比较组件属性。编辑器最多缓存 4 份快照，空闲 10 分钟后失效。"}}}}


def _ctx_under(path, parent):
    return path == parent or path.startswith(parent + "/")


def _ctx_local(root, rel):
    if not rel or "\\" in rel or ":" in rel or any(p in ("", ".", "..") for p in rel.split("/")):
        raise ValueError("Expected a project-relative path")
    path = os.path.join(root, *rel.split("/"))
    # Reject all link/junction hops, even ones that end back inside Assets.
    if os.path.normcase(os.path.realpath(path)) != os.path.normcase(os.path.abspath(path)):
        raise ValueError("Linked paths are outside the scan scope")
    return path


class _CtxScan:
    def __init__(self, root):
        self.root, self.files, self.folders, self.notes = root, [], [], set()
        self.remaining, self.dir_complete = 80 * 1024 * 1024, True
        self.target, self.evidence = "", {s:[] for s in _CTX_SECTIONS}
        self.counts = {s:0 for s in _CTX_SECTIONS}
        self.unreadable_configs = False
        self.loader_arguments = {}

    def read(self, rel, cap=1024*1024, head=False):
        try:
            path = _ctx_local(self.root, rel)
            size = os.path.getsize(path)
            need = min(size, cap) if head else size
            if need > cap or need > self.remaining:
                self.notes.add("scanBudget: large files or total byte limit; unexamined evidence is unknown")
                return None
            self.remaining -= need
            with open(path, "rb") as stream:
                b = stream.read(need)
            if b"\x00" in b:
                self.notes.add("binaryAssets: serialized content unavailable without Editor")
                return None
            return b.decode("utf-8-sig").replace("\r\n","\n").replace("\r","\n")
        except (ValueError, OSError, UnicodeError):
            self.notes.add("unreadableOrLinked: source evidence unavailable")
            return None

    def walk(self):
        # No traversal of Unity caches, VCS, samples ending in ~, symlinks or junctions.
        # Bound both discovery and subsequent reads even for a hostile/very large project.
        _ctx_local(self.root, "Assets")
        pending, file_budget = ["Assets"], 60000
        while pending and len(self.folders) < 12000:
            rel = pending.pop()
            self.folders.append(rel)
            try:
                with os.scandir(_ctx_local(self.root, rel)) as entries:
                    children = []
                    for e in entries:
                        file_budget -= 1
                        if file_budget < 0:
                            self.dir_complete = False
                            return
                        if e.name.startswith(".") or e.name.endswith("~"): continue
                        rp = rel + "/" + e.name
                        if e.is_symlink() or (os.name == "nt" and e.stat(follow_symlinks=False).st_file_attributes & 1024):
                            self.notes.add("linksExcluded: linked assets/directories are outside scope")
                            continue
                        if e.is_dir(follow_symlinks=False): children.append(rp)
                        elif e.is_file(follow_symlinks=False): self.files.append(rp)
                    pending.extend(sorted(children, reverse=True))
            except (OSError, ValueError):
                self.dir_complete = False
        if pending: self.dir_complete = False

    def add(self, section, kind, path, line, value, **extra):
        self.counts[section] += 1
        if len(self.evidence[section]) < 5150:
            self.evidence[section].append(dict(kind=kind, path=path, line=line, value=value, **extra))
        else: self.notes.add("evidenceCap: additional evidence not retained; narrow scope")


# Review prompts, not a proof of data flow. Inspect method bodies after masking strings/comments.
_CTX_METHOD_BODY = re.compile(
    r"\b(?:void|IEnumerator|Task|UniTask|Awaitable|ValueTask)(?:\s*<[^;{}()]{1,256}>)?\s+"
    r"(\w+)\s*\([^;{}]{0,1024}?\)\s*\{")
_CTX_ASYNC_STEP = re.compile(
    r"(?P<awaited>\bawait\b)|(?P<sky>\bRenderSettings\s*\.\s*skybox\s*=(?!=|>))"
    r"|(?P<mount>\bAddComponent\s*(?=[<(]))|(?P<access>\b(?:gameObject|transform)\s*\.)"
    r"|(?P<call>\b\w+)\s*\(")
_CTX_EXIT_METHOD = re.compile(r"(?:On)?(?:Exit|Leave|Unload|Destroy|Disable|Dispose|Release|Cleanup|Clear)(?:Async)?$", re.I)
_CTX_CHECK_HINTS = (
    ("session", r"\b(?:IsCurrent|CanContinue|IsCancellationRequested|ThrowIfCancellationRequested|IsDisposed|IsExited|_?exited|_?disposed|_?generation|_?sessionId|_?epoch)\b"),
    ("component", r"!\s*this\b|\bthis\s*(?:==|!=)\s*null\b|\b(?:IsAlive|isActiveAndEnabled)\b"),
    ("nullCheck", r"(?:==|!=|\bis)\s*null\b|!\s*\w+\s*\)"),
    ("ownership", r"\b(?:Owns|IsOwner|ReferenceEquals|_?owner)\b|RenderSettings\s*\.\s*skybox\s*(?:==|!=)"),
)


def _ctx_async_review(scan, rel, code, closing, line):
    methods, mounts = [], {}
    for m in _CTX_METHOD_BODY.finditer(code):
        end = closing.get(m.end()-1)
        if end is None: continue
        methods.append((m[1], m.end(), end))
        mount = _CTX_MOUNT.search(code, m.end(), end)
        if mount: mounts.setdefault(m[1], []).append(line(mount.start()))
    for method, start, end in methods:
        leaving = bool(_CTX_EXIT_METHOD.fullmatch(method))
        wait = None
        for item in _CTX_ASYNC_STEP.finditer(code, start, end):
            pos = item.start()
            if item["awaited"]:
                wait = pos
                continue
            via, key = [], None
            resume = wait
            if item["sky"]:
                direct = re.match(r"\s*await\b", code[item.end():item.end()+128])
                if direct: resume = item.end()+direct.end()-5
                if leaving: key = "restoreOwnership"
                elif resume is not None: key = "globalWriteAfterAwait"
            elif wait is not None:
                if item["mount"]: key = "mountAfterAwait"
                elif item["access"]:
                    # Avoid counting gameObject.AddComponent twice.
                    if not re.match(r"\s*AddComponent\b", code[item.end():item.end()+128]):
                        key = "componentAccessAfterAwait"
                elif item["call"] in mounts:
                    key, via = "mountCallAfterAwait", mounts[item["call"]][:8]
            if not key: continue
            segment = code[max(start if resume is None else resume, pos-1500):pos]
            hints = [name for name, pattern in _CTX_CHECK_HINTS if re.search(pattern, segment, re.I)]
            checks = {"globalWriteAfterAwait": ["session","nullCheck","ownership"],
                      "restoreOwnership": ["ownership"]}.get(key, ["session","component"])
            scan.add("asyncRisks", key, rel, line(pos), item["call"] or item[0].strip(),
                     method=method, awaitLine=line(resume) if resume is not None else None,
                     mountCandidateLines=via, guardHints=hints,
                     review=[name for name in checks if name not in hints],
                     runtimeObserved=False, assessment="manualReview")
            scan.notes.add("asyncRisks: lexical sites and nearby guard hints only; confirm branch order, object lifetime and ownership across calls")


def _ctx_mask_cs(text):
    # Remove comments and literal contents without shifting offsets or line numbers.
    return _CTX_CSTOKEN.sub(lambda m: re.sub(r"[^\n]", " ", m.group()), text)


def _ctx_loader_argument(text, code, start, position):
    # Walk the masked source so commas inside strings, comments, calls, generic
    # arguments and initializer blocks do not count as parameter separators.
    stack, number, left = [], 1, start
    pairs = {"(":")", "[":"]", "{":"}", "<":">"}
    for i in range(start, min(start+4096,len(code))):
        c = code[i]
        if not stack and c in ",)":
            if number == position:
                return _CTX_CSTOKEN.sub(lambda m:" " if m[0].startswith("/") else m[0], text[left:i])
            if c == ")": break
            number, left = number+1, i+1
        elif c in pairs:
            stack.append(pairs[c])
        elif stack and c == stack[-1]:
            stack.pop()
        elif c in ")]}" or (not stack and c in ":;"):
            # Unbalanced expressions and reordered named arguments are not evidence.
            break
    return ""


def _ctx_loader_evidence(scan, calls, constants, resources, file_set):
    # Resolve after all local scripts were inspected. No execution, reflection or
    # fallback from a dynamic expression to an arbitrary string elsewhere in a file.
    by_name, by_filename = {}, {}
    for path in scan.files:
        stem, ext = os.path.splitext(path.rsplit("/", 1)[-1])
        if ext.lower() not in ("", ".meta", ".cs", ".asmdef", ".asmref"):
            by_name.setdefault(stem.casefold(), []).append(path)
            by_filename.setdefault((stem+ext).casefold(), []).append(path)
    for rel, n, caller, name, key, ref, position, rule in calls:
        extra = {}
        if ref:
            rows = constants.get(ref, [])
            if len(rows) == 1:
                key, declaration = rows[0]
                extra["constant"] = declaration
        scan.add("loaders", "callSiteCandidate", rel, n, name, resourceKey=key,
                 sourceLifecycle=caller, argument=position, **extra)
        if not key:
            scan.notes.add("dynamicKeys: computed, shadowed or ambiguous loader arguments are unresolved")
            continue
        exact, basis = [], "unknown"
        api = ".".join(name.split(".")[-2:])
        if api in ("Resources.Load", "Resources.LoadAsync", "Resources.LoadAll"):
            exact, basis = resources.get(key, []), "resourcesPath"
        elif api == "AssetDatabase.LoadAssetAtPath":
            exact, basis = ([key] if key in file_set else []), "assetPath"
        elif api.startswith("Loader.Load") or rule:
            filename = key.rsplit("/",1)[-1].casefold()
            if filename in by_filename or filename.endswith(".mp4"):
                exact, basis = by_filename.get(filename, []), "assetFileName"
            else:
                exact, basis = by_name.get(filename, []), "assetName"
            scan.notes.add("loader: matching file names are candidates only; bundle contents and actual loads are unknown")
        scan.add("resources", "constantLoaderArgument" if extra else "literalLoaderArgument",
                 rel, n, key, loader=name, argument=position, assetCandidates=exact[:20], candidateCount=len(exact),
                 basis=basis, resolution="assetCandidate" if len(exact)==1 else "ambiguous" if exact else "unknown", **extra)
        for p in exact[:20]:
            scan.add("dependencies","resourcesKeyCandidate",rel,n,p,via=key)
            if _ctx_cross(scan, p): scan.add("crossPointRisks","resourceKeyCandidate",rel,n,p)


def _ctx_scripts(scan, sources, identity, resources, file_set):
    import bisect
    classes, hook_candidates, declared_hooks, site_calls = [], [], {}, []
    constants, loader_calls = {}, []
    for rel in sources:
        text = scan.read(rel)
        if text is None: continue
        code = _ctx_mask_cs(text)
        ends = [m.start() for m in re.finditer("\n", code)]
        line = lambda i: 1 + bisect.bisect_left(ends, i)
        namespaces = sorted(set(re.findall(r"\bnamespace\s+([\w.]+)", code)))
        class_braces = {}
        for m in _CTX_CLASS.finditer(code):
            name, base = m.group(1), (m.group(2) or "").strip()[:150]
            obvious = bool(re.search(r"\b(?:ModuleBase|MonoBehaviour)\b", base))
            classes.append((name, namespaces, base, rel, line(m.start()), obvious))
            brace = re.match(r"[^{};]*\{", code[m.end():m.end()+500])
            if brace: class_braces[m.end()+brace.end()-1] = name
        # Associate call sites with the enclosing lifecycle body, not merely the preceding line.
        # Brace pairs are computed after masking comments/strings; a missing brace is unknown.
        opened, closing, type_stack, blocks, scopes = [], {}, [], [], []
        for token in re.finditer(r"[{}]",code):
            if token[0]=="{":
                opened.append(token.start())
                if token.start() in class_braces: type_stack.append(token.start())
            elif opened:
                left = opened.pop()
                closing[left] = token.start()
                if type_stack and type_stack[-1] == left: type_stack.pop()
            blocks.append(token.start())
            scopes.append((type_stack[-1] if type_stack else None, opened[-1] if opened else None))
        _ctx_async_review(scan, rel, code, closing, line)
        def scope(pos):
            i = bisect.bisect_left(blocks, pos)-1
            return scopes[i] if i >= 0 else (None, None)
        # A competing parameter/local declaration makes unqualified lookup unsafe.
        shadowed = set(re.findall(r"\b(?!return\b|await\b)\w+[?<>\[\]]*\s+(\w+)\s*(?=[,);])", code))
        for dec in _CTX_CONST.finditer(code):
            cls, block = scope(dec.start())
            if cls is None or cls != block:
                shadowed.add(dec[1])
                continue
            lit = _CTX_LITERAL.match(text, dec.end(), dec.end()+400)
            # Retain unresolved declarations as well. A second declaration under
            # another #if branch must never make the literal branch look unique.
            key = lit[1] if lit and text[lit.end():lit.end()+1] == ";" else None
            row = (key, dict(name=dec[1], path=rel, line=line(dec.start()), declaringType=class_braces[cls]))
            constants.setdefault((rel, cls, dec[1]), []).append(row)
            constants.setdefault((class_braces[cls], dec[1]), []).append(row)
        for local_name in re.finditer(r"\b(?:var|string|String|object)\s+(\w+)\s*=", code):
            cls, block = scope(local_name.start())
            if cls != block or re.search(r"[(,]\s*$", code[max(0,local_name.start()-64):local_name.start()]):
                shadowed.add(local_name[1])
        spans=[]
        for m in _CTX_LIFE.finditer(code):
            ev = (m[1], rel, line(m.start()))
            scan.add("lifecycle", "declarationCandidate", rel, ev[2], ev[0])
            declared_hooks.setdefault(ev[0], []).append({"path":rel,"line":ev[2]})
            brace = re.match(r"[^{};]*\)\s*\{", code[m.end():m.end()+512])
            if brace:
                left=m.end()+brace.end()-1
                if left in closing: spans.append((left,closing[left],ev[0]))
            if ev[0] in ("Awake","Start","OnEnable"): hook_candidates.append(ev)
        begins=[sp[0] for sp in spans]
        def owner(pos):
            i=bisect.bisect_left(begins,pos)-1
            return spans[i][2] if i>=0 and pos<spans[i][1] else None
        for call in re.finditer(r"\b(?:(\w+)\s*\.\s*)?((?:On)?(?:Enter|Exit|Leave|Release|Unload|Load|Init|Initialize)(?:Async)?|Dispose)\s*\(", code):
            caller=owner(call.start())
            if caller and len(site_calls)<5000: site_calls.append((caller,call[2],call[1],rel,line(call.start())))
            elif caller: scan.notes.add("callSiteLimit: remaining lexical call sites not expanded")
        for m in _CTX_MOUNT.finditer(code):
            typ = m[1] or m[2] or "unknown"
            scan.add("mounts", "runtimeAddComponentCallSite", rel, line(m.start()), typ,
                     execution="notObserved",sourceLifecycle=owner(m.start()))
        for m in _CTX_LOAD.finditer(code):
            # Exclude declarations; this is lexical evidence, not dynamic call resolution.
            suffix = code[m.end():m.end()+250]
            if re.match(r"[^();{}]*\)\s*(?:where\b[^{};]*)?(?:\{|=>)", suffix): continue
            name = (re.sub(r"\s+", "", m[1])+"." if m[1] else "") + m[2]
            rule = next((candidate for candidate in (name, ".".join(name.split(".")[-2:]), m[2])
                         if candidate in scan.loader_arguments), None)
            position = scan.loader_arguments.get(rule, 1)
            raw = _ctx_loader_argument(text, code, m.end(), position)
            lit = _CTX_LITERAL.fullmatch(raw)
            key = lit[1] if lit else None
            arg, ref = _CTX_ARG.fullmatch(raw), None
            if arg:
                ident = re.sub(r"\s+", "", arg[1])
                if "." in ident: ref = tuple(ident.split("."))
                elif ident not in shadowed: ref = (rel, scope(m.start())[0], ident)
            if len(loader_calls) < 5150:
                loader_calls.append((rel, line(m.start()), owner(m.start()), name, key, ref, position, rule))
            else: scan.notes.add("loaderLimit: remaining loader call sites not expanded")
    _ctx_loader_evidence(scan, loader_calls, constants, resources, file_set)
    for caller,callee,receiver,rel,n in site_calls:
        targets=declared_hooks.get(callee,[])
        scan.add("lifecycle","sourceCallCandidate",rel,n,callee,caller=caller,receiver=receiver,
                 declarationCandidates=targets[:8], candidateCount=len(targets),runtimeObserved=False)
    configured = set(v for k,v in identity if k=="ClassName" and v)
    ns = set(v for k,v in identity if k=="Namespace" and v)
    matching = []
    for name, spaces, base, rel, n, obvious in classes:
        if not configured:
            if obvious: matching.append((name,rel,n,"baseTypeCandidate"))
            continue
        for ident in configured:
            short = ident.rsplit(".",1)[-1]
            wanted = {ident.rsplit(".",1)[0]} if "." in ident else ns
            if name == short and (not wanted or wanted.intersection(spaces)):
                kind = "configuredDeclaration" if len(spaces)<=1 and len(configured)==1 and len(wanted)<=1 else "configuredCandidate"
                matching.append((name,rel,n,kind))
                break
    for name, rel, n, k in matching:
        scan.add("entry",k,rel,n,name,resolution="uniqueStaticMatch" if len(matching)==1 and k=="configuredDeclaration" else "candidate")
    if not matching:
        for name, rel, n in hook_candidates:
            scan.add("entry","unityMessageCandidate",rel,n,name,resolution="candidate")
    if not (len(matching)==1 and matching[0][3]=="configuredDeclaration"):
        scan.notes.add("entry: no single configured declaration proved; candidates are not an observed runtime entry")


def _ctx_cross(scan, path):
    # Only known module boundaries imply cross-point risk; a shared framework is not another point.
    return any(other != scan.target and not _ctx_under(scan.target,other) and _ctx_under(path,other)
               for other in scan.modules)

def _ctx_nodes(scan, path, body):
    # Text Unity YAML, not names scraped out of arbitrary components/quoted fields.
    # Variant/nested prefab expansion is intentionally reserved for Editor evidence.
    objects, transforms = {}, {}
    docs = re.compile(r"^--- !u!(\d+) &(-?\d+)(?:\s+stripped)?[ \t]*$",re.M)
    rows = list(docs.finditer(body))
    lines = body.splitlines()
    import bisect
    offsets = [m.start() for m in re.finditer("\n", body)]
    for i,m in enumerate(rows):
        if m[1]=="1001": scan.notes.add("nestedPrefab: inherited/overridden nodes require Editor snapshot")
        if m[1] not in ("1","4","224"): continue
        start = 1 + bisect.bisect_left(offsets, m.start())
        end = bisect.bisect_left(offsets, rows[i+1].start()) if i+1<len(rows) else len(lines)
        fields = {}
        for j in range(start,min(end,len(lines))):
            f = re.match(r"^  (m_Name|m_IsActive|m_GameObject|m_Father):\s*(.*?)\s*$",lines[j])
            if f: fields[f[1]] = (f[2], j+1)
        if m[1]=="1" and "m_Name" in fields:
            objects[m[2]] = (fields["m_Name"],fields.get("m_IsActive",("unknown",))[0])
        elif "m_GameObject" in fields:
            read_id = lambda k: re.search(r"\bfileID:\s*(-?\d+)",fields.get(k,("",))[0])
            go,father = read_id("m_GameObject"),read_id("m_Father")
            if go: transforms[m[2]]=(go[1],father[1] if father else None)
    parents={go: transforms.get(father, (None,None))[0] for go,father in transforms.values()}
    for fid,((name,n),state) in objects.items():
        chain,seen,p=[name],{fid},parents.get(fid)
        while p in objects and p not in seen and len(chain)<64:
            seen.add(p); chain.append(objects[p][0][0]); p=parents.get(p)
        scan.add("nodes","serializedGameObject",path,n,name,fileID=fid,
                 nodePath="/".join(reversed(chain)), activeSelf={"0":False,"1":True}.get(state))
    if not objects: scan.notes.add("prefabNodes: serialized hierarchy not established; use Editor snapshot")


def _ctx_assets(scan, local, identity, sections):
    from collections import deque
    need_reverse = "reverseImpacts" in sections or "crossPointRisks" in sections
    need_graph = need_reverse or "dependencies" in sections
    ids, resources = {}, {}
    scan.files.sort()
    file_set=set(scan.files)
    for f in scan.files:
        if "/Resources/" in f and not f.endswith(".meta"):
            key=os.path.splitext(f.rsplit("/Resources/",1)[1])[0]
            resources.setdefault(key,[]).append(f)
        if need_graph and f.endswith(".meta"):
            pre=scan.read(f, 220, head=True)
            m=re.search(r"^guid:\s*([a-fA-F0-9]{32})\s*$", pre or "", re.M)
            if m and (f[:-5] in file_set or f[:-5] in scan.folder_set): ids.setdefault(m[1].lower(),[]).append(f[:-5])
            elif m: scan.notes.add("orphanOrUnindexedMeta: orphaned or out-of-scope assets are not resolved")
    # Local source evidence takes priority over broad optional external scans.
    _ctx_scripts(scan,sorted(f for f in local if f.endswith(".cs") and "/Editor/" not in f),identity,resources,file_set)
    if not need_graph:
        if "nodes" in sections:
            for path in sorted(p for p in local if p.endswith(".prefab")):
                body = scan.read(path)
                if body is not None: _ctx_nodes(scan, path, body)
        return
    local_ids = {g for g,paths in ids.items() if any(_ctx_under(p,scan.target) for p in paths)}
    serial = lambda f: f.lower().endswith(_CTX_SERIAL)
    done=set()
    todo=deque((p,0) for p in sorted(local) if serial(p))
    while todo:
        path,depth=todo.popleft()
        if path in done: continue
        done.add(path)
        if len(done)>3000:
            scan.notes.add("dependencyWalk: document limit; remaining edges unknown"); break
        body=scan.read(path)
        if body is None: continue
        if path.endswith(".prefab") and _ctx_under(path,scan.target): _ctx_nodes(scan,path,body)
        for n,line in enumerate(body.splitlines(),1):
            for m in _CTX_GUID.finditer(line):
                g=m[1].lower()
                if g.startswith("0000000000000000"): continue
                if len(ids.get(g,[]))!=1:
                    scan.add("dependencies","unresolvedGuid" if g not in ids else "ambiguousGuid",path,n,g,
                             assetCandidates=ids.get(g,[])[:20],depth=depth)
                    scan.notes.add("guidIdentity: unresolved/duplicate GUID; packages and binary assets are not proof of missing")
                    continue
                dest=ids[g][0]
                scan.add("dependencies","serializedGuid",path,n,dest,guid=g,depth=depth)
                if _ctx_cross(scan,dest):
                    scan.add("crossPointRisks","referenceToOtherModule",path,n,dest,depth=depth)
                if depth<3 and serial(dest) and dest not in done: todo.append((dest,depth+1))
                elif depth>=3 and serial(dest) and dest not in done: scan.notes.add("dependencyDepth: deeper edges not expanded")
    if need_reverse:
        for path in scan.files:
            if not serial(path) or _ctx_under(path,scan.target): continue
            body=scan.read(path)
            if body is None: continue
            for n,line in enumerate(body.splitlines(),1):
                for m in _CTX_GUID.finditer(line):
                    g=m[1].lower()
                    if g in local_ids:
                        targets=ids[g]
                        scan.add("reverseImpacts","incomingSerializedGuid" if len(targets)==1 else "ambiguousIncomingGuid",
                                 path,n,targets[0] if len(targets)==1 else g,assetCandidates=targets[:20])
                        if len(targets)==1 and _ctx_cross(scan,path):
                            scan.add("crossPointRisks","incomingFromOtherModule",path,n,targets[0])
    return resources


_PREFAB_OPTIONS = ("prefabRoot","prefabComponent","prefabIncludeInactive","prefabPageSize","prefabCursor","prefabSince")


def _ctx_prefab_failure(reason, code="prefabUnavailable"):
    # Legacy editors may return Exception.ToString(), including local source paths.
    message = re.split(r"[\r\n]|\s+at\s+[\w.]+\(", str(reason), maxsplit=1)[0][:300].strip()
    action = "Check the bound editor and exact asset path, then request the first page again."
    if code == "ambiguousPrefabPath" or "Ambiguous Prefab path" in message:
        code, message = "ambiguousPrefabPath", "Ambiguous Prefab path. Multiple siblings have the same name."
        action = "Choose a candidate indexPath as prefabRoot. If none are listed, page the parent first."
    elif "Stale" in message or "Expired" in message:
        code, action = "stalePrefabSnapshot", "Restart without prefabCursor or prefabSince."
    return dict(ok=False, status="unknown", errorCode=code, reason=message or "Prefab unavailable",
                nextAction=action)


def _ctx_attach_prefab(result, root, module, args):
    try:
        snapshot = _ctx_snapshot(root, module, args.get("prefabSnapshot",""), args)
    except (ValueError, OSError) as exc:
        snapshot = _ctx_prefab_failure(exc, "invalidPrefabRequest")
    result["editorPrefab"] = snapshot
    if snapshot["status"] != "observed":
        # Module discovery can succeed while the requested snapshot is unavailable.
        result.update(ok=False, moduleStatus=result["status"], status="unknown",
                      error=snapshot["reason"], errorCode=snapshot["errorCode"], nextAction=snapshot["nextAction"])
    return result


def _ctx_snapshot(root, module, rel, args):
    if not _ctx_under(rel,module) or not rel.endswith(".prefab") or not os.path.isfile(_ctx_local(root, rel)):
        raise ValueError("Prefab snapshot requires an exact existing prefab path inside the resolved module")
    options={k:args[k] for k in _PREFAB_OPTIONS if k in args}
    for key,limit in (("prefabRoot",4096),("prefabComponent",512),("prefabCursor",64),("prefabSince",64)):
        if key in options and (not options[key].strip() or "\x00" in options[key] or len(options[key])>limit):
            raise ValueError("Invalid " + key)
    if options:
        options.setdefault("prefabPageSize",128)
    # The receiving editor independently verifies project identity in this SAME request.
    try:
        with UP._lock:
            if not UP.project_path or os.path.normcase(os.path.realpath(UP.project_path)) != os.path.normcase(root):
                return _ctx_prefab_failure("No matching bound Unity Editor", "editorNotBound")
            r=_unity_call("module_context_prefab",json.dumps({"projectPath":root,"assetPath":rel,**options}), timeout_s=8)
        v=json.loads(r["message"])
        if not isinstance(v,dict) or v.get("assetPath")!=rel or os.path.normcase(v.get("projectPath",""))!=os.path.normcase(root):
            raise ValueError("Editor evidence identity mismatch")
        if v.get("errorCode") == "ambiguousPrefabPath":
            candidates, count = v.get("candidates"), v.get("candidateCount")
            if (not isinstance(candidates,list) or not 2 <= len(candidates) <= 16 or
                    type(count) is not int or count < len(candidates)):
                raise ValueError("Invalid Prefab path candidates")
            choices = []
            for row in candidates:
                if (not isinstance(row,dict) or not isinstance(row.get("nodePath"),str)
                        or not re.fullmatch(r"@0(?:/[0-9]+)+",row.get("indexPath",""))
                        or type(row.get("activeSelf")) is not bool or type(row.get("childCount")) is not int
                        or row["childCount"] < 0):
                    raise ValueError("Invalid Prefab path candidate")
                choices.append({k:row[k] for k in ("nodePath","indexPath","activeSelf","childCount")})
            return dict(_ctx_prefab_failure("", "ambiguousPrefabPath"), assetPath=rel,
                        candidates=choices, candidateCount=count, truncated=count>len(choices))
        if v.get("ok") is False or v.get("errorCode"):
            return _ctx_prefab_failure(v.get("reason","Editor did not return a Prefab snapshot"))
        if "nodes" in v:
            rows,offset,count,total=v["nodes"],v["offset"],v["returned"],v["total"]
            if (not isinstance(rows,list) or not all(isinstance(row,dict) for row in rows)
                    or any(type(n) is not int or n<0 for n in (offset,count,total))
                    or not isinstance(v["snapshotId"],str) or not v["snapshotId"]
                    or count!=len(rows) or count>options.get("prefabPageSize",128) or offset+count>total
                    or v["truncated"] is not (offset+count<total) or (not count and total)
                    or v["nextCursor"]!=(v["snapshotId"]+":"+str(offset+count) if v["truncated"] else "")
                    or v.get("since","")!=options.get("prefabSince","")
                    or options.get("prefabCursor","")!=(v["snapshotId"]+":"+str(offset) if offset else "")):
                raise ValueError("Invalid or mismatched Prefab page")
            return dict(status="observed",kind="EditorPrefabAsset",assetPath=rel,
                        **{k:v[k] for k in ("nodes","offset","returned","total","snapshotId","nextCursor",
                                           "truncated","since","coverage") if k in v})
        if options:
            raise ValueError("Editor did not apply Prefab page options. Upgrade the Editor Bridge.")
        return dict(status="observed",kind="EditorPrefabAsset", assetPath=rel,
                    structure=json.loads(v["structureJson"]), poiContext=v["poiContext"])
    except (RuntimeError, OSError, TypeError, KeyError, ValueError) as exc:
        return _ctx_prefab_failure(exc)


def module_context_data(args):
    # Reject remote/UNC, device paths and traversal; never implicitly switch project.
    project=args["projectPath"]
    if not project or not os.path.isabs(project) or project.startswith(("//","\\\\")):
        raise ValueError("projectPath must be an absolute local Unity project path")
    root=os.path.realpath(project)
    module=args["module"].strip()
    if not module or len(module)>400 or any(c in module for c in ("\\",":","\x00")):
        raise ValueError("module must be an exact directory name, Assets/... path, Ident or PoiCode")
    exact="/" in module
    if exact and (not module.startswith("Assets/") or any(p in ("",".","..") for p in module.split("/"))):
        raise ValueError("module path must be an exact directory inside Assets")
    if not os.path.isdir(_ctx_local(root,"Assets")) or not os.path.isfile(_ctx_local(root,"ProjectSettings/ProjectVersion.txt")):
        raise ValueError("Expected Unity project Assets and ProjectSettings/ProjectVersion.txt")
    mode=args.get("mode","summary")
    sections=args.get("sections",list(_CTX_SECTIONS))
    scan=_CtxScan(root)
    for item in args.get("loaderArguments", []):
        method = item["method"]
        if (len(method)>160 or not re.fullmatch(r"(?:[^\W\d]\w*\.){0,2}Load\w*",method)
                or method in scan.loader_arguments):
            raise ValueError("loaderArguments requires unique Load* method names with up to two qualifiers")
        scan.loader_arguments[method] = item["argument"]
    scan.loader_arguments.setdefault("LoadVideo", 3)
    version=_xy_inventory_version(scan.read("ProjectSettings/ProjectVersion.txt") or "")
    if args.get("prefabOnly"):
        if not exact or not args.get("prefabSnapshot") or not os.path.isdir(_ctx_local(root, module)):
            raise ValueError("prefabOnly requires an exact Assets/... directory and prefabSnapshot")
        result = dict(ok=True, status="resolved", projectPath=root, unityVersion=version, module=module,
                      modulePath=module, readOnly=True, runtimeObserved=False, sourceKind="prefabOnly",
                      unknowns=["static module evidence not requested"])
        return _ctx_attach_prefab(result, root, module, args)
    scan.walk()
    if not scan.dir_complete: scan.notes.add("discoveryLimit: asset inventory incomplete")
    allowed=set(scan.folders); scan.folder_set=allowed
    configs, modules, candidates={},set(),{}
    # Deterministic discovery irrespective of Win32 enumeration order.
    for path in sorted(f for f in scan.files if f.rsplit("/",1)[-1]=="ModuleConfigAsset.asset"):
        directory=path.rsplit("/",1)[0]
        modules.add(directory)
        body=scan.read(path,192*1024)
        if body is None: scan.unreadable_configs=True
        fields=_xy_inventory_config(body or "")
        configs[directory]=(path,fields)
        if not exact:
            for k in ("Ident","PoiCode"):
                for value,n in fields.get(k,[]):
                    if value==module: candidates.setdefault(directory,[]).append({"kind":k,"path":path,"line":n})
    modules.update(p for p in allowed if p.startswith("Assets/Modules/") and p.count("/")==2)
    scan.modules=modules
    if exact:
        if module in allowed: candidates[module]=[{"kind":"exactDirectory","path":module}]
    else:
        for p in sorted(allowed):
            if p!="Assets" and p.rsplit("/",1)[-1]==module:
                candidates.setdefault(p,[]).append({"kind":"directoryName","path":p})
    suffix_only = not candidates and bool(re.fullmatch(r"[0-9]{4}", module))
    if suffix_only:
        suffix = re.compile(r"(?<![0-9])" + module + r"$")
        for p in sorted(modules):
            path, fields = configs.get(p, (None, {}))
            if suffix.search(p.rsplit("/",1)[-1]):
                candidates.setdefault(p, []).append({"kind":"directorySuffix", "path":p})
            for value, n in fields.get("Ident", []):
                if suffix.search(value):
                    candidates.setdefault(p, []).append({"kind":"identSuffix","path":path,"line":n,"value":value})
    res={"ok":True,"projectPath":root,"unityVersion":version,"module":module,"modulePath":None,
         "readOnly":True,"mode":mode,"sourceKind":"staticProjectFiles","runtimeObserved":False,
         "candidateCount":len(candidates),"candidates":[{"modulePath":p,"basis":candidates[p][:8]} for p in sorted(candidates)[:50]]}
    if suffix_only and candidates:
        res["requiresExactSelection"] = True
        scan.notes.add("numericSuffix: suggested module paths only; confirm the full identity")
    if suffix_only or len(candidates)!=1 or (not exact and (not scan.dir_complete or scan.unreadable_configs)):
        res["status"]="ambiguous" if len(candidates)>1 else "unknown"
        res["unknowns"]=sorted(scan.notes)+["No unique module was selected. Supply an exact Assets/... directory."]
        return res
    target=next(iter(candidates)); scan.target=target; res.update(status="resolved",modulePath=target)
    local=[f for f in scan.files if _ctx_under(f,target)]
    identity=[]
    config,fields=configs.get(target,(None,{}))
    for k,rows in fields.items():
        for value,n in rows:
            identity.append((k,value))
            scan.add("config","moduleConfigField",config,n,value,field=k)
    if not fields: scan.notes.add("optionalAdapter: no ARMaz/Rokid module identity observed; generic evidence only")
    for path in sorted(p for p in local if p.endswith((".asmdef",".asmref"))):
        body=scan.read(path)
        try:
            asm=json.loads(body or "")
            for field in ("name","references","reference"):
                raw=asm.get(field,[])
                arr=raw if isinstance(raw,list) else [raw]
                for v in arr:
                    if not isinstance(v,str): continue
                    field_pos=body.find(json.dumps(field))
                    pos=body.find(json.dumps(v,ensure_ascii=False),max(0,field_pos))
                    n=(body.count("\n",0,pos)+1) if pos>=0 else None
                    scan.add("config" if field=="name" else "dependencies","assembly"+field.title(),path,n,v)
        except (ValueError, AttributeError): scan.notes.add("assemblyConfig: invalid or unreadable")
    _ctx_assets(scan,local,identity,sections)
    scan.notes.update(("runtime: execution, callbacks and activation not observed; use session trace",
                       "coverage: static lexical C# candidates and serialized Assets GUIDs only; reflection, active compilation branches, packages and dynamic addresses are unknown"))
    if scan.counts["mounts"]: res["mountPolicy"]="AddComponent is a runtime call site, not a missing serialized component"
    res["counts"]={s:scan.counts[s] for s in sections}
    res["evidence"]={}
    offset=args.get("offset",0) if mode=="expand" else 0
    limit=args.get("limit",40) if mode=="expand" else 2
    res["page"]={"offset":offset,"perSection":limit}
    for s in sections: res["evidence"][s]=scan.evidence[s][offset:offset+limit]
    res["unknowns"]=sorted(scan.notes)
    if "prefabSnapshot" in args or any(k in args for k in _PREFAB_OPTIONS):
        return _ctx_attach_prefab(res, root, target, args)
    return res


def run_module_context(args):
    try:
        return json.dumps(module_context_data(args),ensure_ascii=False)
    except (KeyError,OSError,ValueError,TypeError) as exc:
        return json.dumps({"ok":False,"status":"unknown","readOnly":True,"error":str(exc)},ensure_ascii=False)

ALL_TOOLS.append(_CTX_SCHEMA)

# ═══════════════ 工具分组（保留给 stdio 按需裁剪工具列表）═══════════════
# Single-file MCP worker: uses the project's existing Pipeline request path + locked multi-transport binding.
_VERIFY_PREFIX = "Framework.XYEditor.Bridge.VerifyTests.XYLifecycleEditTests."
_VERIFY_ASSEMBLY = "XY.Bridge.Verify.EditMode"
_VERIFY_CASES = {"NormalEntryExit": "normal", "FastExitBeforeLoad": "fast",
                 "GuardedDelayedA": "guarded", "StaleWriteNegativeControl": "stale"}
_VERIFY_TOOL = {
    "name": "unity_verify",
    "description": "按固定工程和源文件变更指纹核对编译；isolatedFixture=true 仅在已授权的隔离 Editor 用 Pipeline 测试/等待运行四个受控用例。不是业务场景、DLL、打包、播放或真机验收。",
    "inputSchema": {"type": "object", "additionalProperties": False, "required": ["projectPath", "changeId", "changes"],
                    "properties": {"projectPath": {"type": "string"}, "changeId": {"type": "string", "minLength": 1, "maxLength": 128},
                        "changes": {"type": "array", "minItems": 1, "maxItems": 32, "items": {"type": "object",
                            "required": ["path", "sha256"], "additionalProperties": False,
                            "properties": {"path": {"type": "string", "description": "Assets/ 或 Packages/ 内相对文件"},
                                           "sha256": {"type": "string", "pattern": "^[a-fA-F0-9]{64}$"}}}},
                        "isolatedFixture": {"type": "boolean", "default": False, "description": "调用者已确认此 Editor 是专用隔离测试实例，且允许执行本工具的四个 EditMode 测试。"}}}
}


def _verify_sources(project, changes):
    if not isinstance(changes, list) or not 1 <= len(changes) <= 32:
        raise ValueError("changes requires 1..32 project file fingerprints")
    seen, manifest, total = set(), [], 0
    root = os.path.realpath(project)
    for item in changes:
        if not isinstance(item, dict) or set(item) != {"path", "sha256"}:
            raise ValueError("changes item requires only path and sha256")
        rel, sha = item["path"], item["sha256"]
        parts = rel.split("/") if isinstance(rel, str) else []
        if (not isinstance(sha, str) or not re.fullmatch("[0-9a-fA-F]{64}", sha)
                or len(parts) < 2 or parts[0] not in ("Assets", "Packages")
                or any(not p or p in (".", "..") or ":" in p or "\\" in p or "\x00" in p for p in parts)):
            raise ValueError("invalid project-relative change fingerprint")
        full = os.path.realpath(os.path.join(root, *parts))
        asset_root = os.path.join(root, parts[0])
        if os.path.normcase(os.path.commonpath([full, asset_root])) != os.path.normcase(asset_root) or not os.path.isfile(full):
            raise ValueError("missing or outside-project change: " + rel)
        if os.path.normcase(full) in seen:
            raise ValueError("duplicate change: " + rel)
        seen.add(os.path.normcase(full))
        remaining = 64 * 1024 * 1024 - total
        if os.path.getsize(full) > remaining:
            raise ValueError("change input exceeds 64 MiB manifest limit")
        digest = hashlib.sha256()
        with open(full, "rb") as stream:
            while True:
                block = stream.read(1024 * 1024)
                if not block: break
                total += len(block)
                if total > 64 * 1024 * 1024: raise ValueError("change input exceeds 64 MiB manifest limit")
                digest.update(block)
        if digest.hexdigest() != sha.lower(): raise ValueError("source fingerprint changed: " + rel)
        manifest.append({"path": rel, "sha256": sha.lower()})
    manifest.sort(key=lambda x: x["path"])
    return hashlib.sha256(json.dumps(manifest, sort_keys=True, ensure_ascii=False, separators=(",",":")).encode("utf-8")).hexdigest()


def _verify_exec(command, parameters=None, seconds=10):
    return pipeline_request("/api/exec", {"command": command, "parameters": parameters or {}, "timeout": seconds * 1000}, seconds)


def _verify_object(command, parameters=None):
    ok, env = _verify_exec(command, parameters)
    value = env.get("result")
    if not ok or env.get("success") is not True or not isinstance(value, dict):
        raise ValueError("%s: %s" % (command, str(env.get("errorDetails") or env.get("error") or "unexpected reply")[:1024]))
    return value


def _verify_ready(project):
    editor = _verify_object("editor status")
    if (not _same_project(editor.get("projectPath"), project) or editor.get("status") != "ready" or
            editor.get("compiling") is not False or editor.get("domainReloadInProgress") is not False or
            editor.get("playMode") != "stopped" or type(editor.get("codeLoadCount")) is not int):
        raise ValueError("Editor not provably idle/stopped in this project; no fixture result can be accepted")
    return {k:editor.get(k) for k in ("projectPath", "unityVersion", "codeLoadCount", "status", "playMode")}


def _verify_evaluate(rows, report):
    expected = {_VERIFY_PREFIX + k: v for k, v in _VERIFY_CASES.items()}
    rows = rows if isinstance(rows,list) else []
    seen = set()
    for row in rows:
        if not isinstance(row, dict): raise ValueError("invalid test record")
        name = row.get("fullName")
        if name not in expected or name in seen: raise ValueError("unexpected or duplicate test result")
        seen.add(name)
        msg = row.get("message") or ""
        case = {"test":name,"testStatus":row.get("status"), "stackTrace":(row.get("stackTrace") or "")[:4096]}
        report["cases"].append(case)
        if not isinstance(msg,str) or not msg.startswith("XYVERIFY1:") or len(msg) > 10000:
            case["diagnostic"] = str(msg)[:1500]
            raise ValueError("missing or incomplete fixture evidence: " + name)
        evidence = json.loads(msg[len("XYVERIFY1:"):])
        case["evidence"] = evidence
        mode = expected[name]
        if not isinstance(evidence, dict) or evidence.get("scenario") != mode or not evidence.get("states"):
            raise ValueError("fixture evidence not attributable: " + name)
        # Unity JsonUtility serializes a null inline event as an empty object with seq=0.
        first = evidence.get("firstAnomaly")
        if isinstance(first, dict) and first.get("seq") == 0 and not first.get("classification"):
            evidence["firstAnomaly"] = None
        if row.get("status") != "Passed" or evidence.get("status") != "passed":
            report["firstAnomaly"] = evidence.get("firstAnomaly") or {"reason":evidence.get("problem"),"case":mode}
            raise ValueError("fixture assertion failed: " + name)
        if (not evidence.get("module","").startswith("xy.verify/") or not evidence.get("epoch") or
                not evidence.get("around") or evidence.get("lateReturns") != (0 if mode=="normal" else 1) or
                evidence.get("staleWrites") != (2 if mode=="stale" else 0) or
                evidence.get("expectedNegativeControl") is not (mode=="stale")):
            raise ValueError("fixture coverage incomplete: " + name)
        first = evidence.get("firstAnomaly")
        if mode=="stale":
            if not isinstance(first,dict) or first.get("classification")!="stale_write" or not first.get("source") or not first.get("line"):
                raise ValueError("negative control missing attributed post-write")
            report["negativeControlObservation"] = first
    if seen != set(expected): raise ValueError("incomplete fixture result set")


def run_verify(args):
    report = {"ok":False, "stage":"input", "cases":[], "firstAnomaly":None, "testSubmitted":False,
              "evidenceScope":{"editor":"not_observed","fixture":"not_run","loadedDllMatchesSources":"unverified",
                               "package":"unverified","videoOrPlayback":"unverified","uninstrumentedSubscriptions":"unverified",
                               "realModuleOrDevice":"unverified","screenshot":"not_captured"}}
    try:
        if not isinstance(args,dict) or set(args)-{"projectPath","changeId","changes","isolatedFixture"}:
            raise ValueError("unsupported verify arguments")
        project, change = args.get("projectPath"), args.get("changeId")
        execute = args.get("isolatedFixture",False)
        if (not isinstance(change,str) or not change.strip() or len(change)>128 or not isinstance(project,str)
                or not os.path.isabs(project) or type(execute) is not bool):
            raise ValueError("explicit absolute projectPath/changeId and boolean isolatedFixture required")
        # Snapshot requires a TCP identity and a Pipeline session. No alternate editor discovery or retry on mismatch.
        snapshot = binding_snapshot(require_tcp=True)
        if not _same_project(project,snapshot.get("projectPath")) or not snapshot.get("editorSessionId") or snapshot.get("pipelineSession") is None:
            raise ValueError("requested project/editor or Pipeline not bound")
        report.update(binding=snapshot,changeId=change,projectPath=project)
        with binding_scope(snapshot):
            changes = args.get("changes")
            report["stage"]="source_before"
            report["sourceManifestSha256"] = _verify_sources(project,changes)
            report["changes"] = changes
            report["stage"]="compile"
            editor = _verify_ready(project)
            report["editor"] = editor
            compiler = _verify_object("script recompile_status")
            report["compiler"] = {k:compiler.get(k) for k in ("status","failed","compilationFailed","errors")}
            if (compiler.get("failed") is not False or compiler.get("compilationFailed") is not False or compiler.get("errors") not in (None,[])
                    or compiler.get("status") not in ("completed","up_to_date","idle")):
                raise ValueError("compiler not clean/ready; no test dispatched")
            gate = _verify_object("job wait",{"condition":{"member":"UnityEditor.EditorUtility.scriptCompilationFailed","op":"equals","value":False},"timeout":2})
            if gate.get("state")!="met" or gate.get("met") is not True or gate.get("value") is not False:
                raise ValueError("live compile-failure flag not observed false; no test dispatched")
            report["evidenceScope"]["editor"]="read_only_compiler_check; not a forced compile of these sources"
            if execute:
                report["stage"]="test_discovery"
                ok, listing = _verify_exec("test list",{"mode":"editor"},30)
                items=listing.get("result")
                if not ok or listing.get("success") is not True or not isinstance(items,list):
                    raise ValueError("controlled fixture not discoverable")
                # The Pipeline's name filter is a partial match: enumerate *all* selected tests before issuing it.
                matches=[]
                for item in items:
                    if not isinstance(item,dict): raise ValueError("invalid test listing")
                    name = item.get("fullName",item.get("FullName"))
                    if not isinstance(name,str): raise ValueError("test list has no reliable names")
                    if _VERIFY_PREFIX.lower() not in name.lower(): continue
                    if (item.get("assembly",item.get("Assembly"))!=_VERIFY_ASSEMBLY or
                            item.get("explicit",item.get("Explicit")) is not False or
                            item.get("mode",item.get("Mode"))!="EditMode"): raise ValueError("unsafe fixture discovery")
                    matches.append(name)
                if sorted(matches)!=sorted(_VERIFY_PREFIX + k for k in _VERIFY_CASES):
                    raise ValueError("fixture unavailable or partial name filter collides")
                # Never start over an existing run. A previous legitimately failed run may report HTTP 400 + result.
                statusOk, statusEnvelope = _verify_exec("test status",{"detail":"summary"})
                status = statusEnvelope.get("result")
                if (not isinstance(status,dict) or status.get("status") not in ("completed","no_tests","cancelled","error")
                        or (not statusOk and statusEnvelope.get("httpStatus") != 400)):
                    raise ValueError("test runner busy/unavailable; not replaced")
                if _verify_ready(project) != editor: raise ValueError("Editor changed before fixture")
                _verify_sources(project,changes)
                report["stage"]="scene_preflight"
                scene = json.loads(_unity_call("verify_scene_ready", "", timeout_s=5).get("message", ""))
                if not isinstance(scene, dict) or scene.get("ok") is not True or scene.get("ready") is not True:
                    raise ValueError(scene.get("error") if isinstance(scene, dict) and scene.get("error") else "Editor scene readiness unverified")
                report["stage"]="test_run"; report["testSubmitted"]=True
                ok, env = _verify_exec("test run",{"mode":"editor","filter":_VERIFY_PREFIX,"filter-type":"TestName","async-tests":False},60)
                if env.get("outcomeUnknown") or env.get("errorCode") == "TIMEOUT" or env.get("httpStatus")==504:
                    report["outcomeUnknown"]=True
                    raise ValueError("test result unknown; never replayed")
                # Accept only this synchronous request's own records. Global status can belong to another caller.
                if not ok or env.get("success") is not True:
                    report["pipelineError"] = str(env.get("errorDetails") or env.get("error") or "failed")[:1500]
                _verify_evaluate(env.get("result"),report)
                if not ok or env.get("success") is not True: raise ValueError("Pipeline reported failure")
                report["evidenceScope"]["fixture"] = "four_controlled_EditMode_test_records"
            report["stage"]="source_after"
            if _verify_ready(project)!=editor or binding_snapshot(require_tcp=True)!=snapshot or _verify_sources(project,changes)!=report["sourceManifestSha256"]:
                raise ValueError("source/project/domain changed during verification")
            report.update(ok=True,stage="done",verdict="controlled_fixture_passed" if execute else "compiler_check_only")
    except Exception as exc:
        report["error"] = str(exc)
        if report["firstAnomaly"] is None: report["firstAnomaly"]={"stage":report["stage"],"reason":str(exc)}
        if report["testSubmitted"] and report["stage"]=="source_after": report["evidenceScope"]["fixture"]="invalidated"
    return PipelineToolResult(json.dumps(report,ensure_ascii=False),not report["ok"])



ALL_TOOLS.append(_VERIFY_TOOL)

TOOL_GROUPS = {
    "core": [  # 基础通讯 & 多工程
        "unity_ping",
        "unity_status",
        "unity_list_projects",
        "unity_use_project",
        "unity_get_console_logs",
        "unity_clear_console",
        "unity_cli",
        "unity_pipeline",
        "unity_pipeline_commands",
        "unity_pipeline_job",
    ],
    "assets": [  # 资源管理 — 6 tools
        "unity_select_asset",
        "unity_find_assets",
        "unity_import_assets",
        "unity_refresh_asset_database",
        "unity_recompile_scripts",
        "unity_get_prefab_structure",
    ],
    "scene": [  # 场景 & 运行时，以及批量编辑验证
        "unity_verify",
        "unity_batch",
        "unity_audit_module",
        "unity_module_context",
        "unity_execute_code",
        "unity_get_selection",
        "unity_get_scene_graph",
        "unity_get_scene_roots",
        "unity_play_mode",
        "unity_screenshot_to_file",
        "unity_get_component",
        "unity_set_property",
    ],
    "shader": ["unity_shadergraph"],
    "inspect": ["unity_physics", "unity_profiler", "unity_asset_preview", "unity_frame_debugger"],
    "events": [  # 事件订阅 & 截屏 — 5 tools
        "unity_trace",
        "unity_subscribe",
        "unity_subscribe_status",
        "unity_poll_events",
        "unity_unsubscribe",
        "unity_screenshot",
    ],
}

# 默认：全部工具（兼容旧配置）
TOOLS = ALL_TOOLS

MAX_RESPONSE_LINE_BYTES = 64 * 1024 * 1024

# 工具索引缓存：TOOLS 在启动时可能按分组重建，用对象身份判断是否需要重建
_TOOL_INDEX_CACHE = (None, None, None)


def _get_tool_index():
    global _TOOL_INDEX_CACHE
    cached_tools, names, by_name = _TOOL_INDEX_CACHE
    if cached_tools is TOOLS:
        return names, by_name
    names = frozenset(t["name"] for t in TOOLS)
    by_name = {t["name"]: t for t in TOOLS}
    _TOOL_INDEX_CACHE = (TOOLS, names, by_name)
    return names, by_name


# tools/list 响应缓存：TOOLS 很大，每次请求重新序列化会重复消耗时间
_TOOLS_LIST_CACHE = (None, None)


def _get_tools_list_json():
    global _TOOLS_LIST_CACHE
    cached_tools, payload = _TOOLS_LIST_CACHE
    if cached_tools is TOOLS and payload is not None:
        return payload
    payload = json.dumps({"tools": TOOLS})
    _TOOLS_LIST_CACHE = (TOOLS, payload)
    return payload


def validate_registry():
    names = [tool["name"] for tool in ALL_TOOLS]
    if len(names) != len(set(names)):
        raise ValueError("MCP 工具名称重复")
    for group, members in TOOL_GROUPS.items():
        if not set(members) <= set(names):
            raise ValueError("分组引用未注册工具: " + group)
    if not set(ADVANCED_MESSAGES) <= set(names):
        raise ValueError("高级工具缺少 schema 注册")

validate_registry()


def handle(name: str, args: dict, close_after: bool = False) -> str:
    tool_names, tool_by_name = _get_tool_index()
    if name not in tool_names:
        return PipelineToolResult(json.dumps({"ok": False, "error": "工具未注册或未在当前分组启用: " + str(name)}, ensure_ascii=False), True)
    if not isinstance(args, dict):
        return PipelineToolResult('{"ok":false,"error":"arguments must be an object"}', True)
    try:
        definition = tool_by_name[name]
        validate_arguments(args, definition["inputSchema"])
    except (ValueError, TypeError) as e:
        return PipelineToolResult(json.dumps({"ok": False, "error": str(e)}, ensure_ascii=False), True)
    return tool_result(_handle_impl(name, args, close_after))


def _unity_call(*args, **kwargs):
    result = UP.call(*args, **kwargs)
    if not result.get("ok"):
        raise RuntimeError(result.get("error", result.get("message", "Unity 请求失败")))
    return result


def _handle_impl(name: str, args: dict, close_after: bool = False) -> str:
    # close_after 默认 False：stdio 进程常驻，复用同一条 TCP 连接，
    # 避免每次工具调用都断开重连（重连要扫实例目录 + 暖场 ping，最多 5s）。
    # 需要强制本次调用后关闭连接时显式传 True。
    try:
        if name == "unity_verify":
            return run_verify(args)
        if name == "unity_batch":
            return run_batch(args)
        if name == "unity_module_context":
            return run_module_context(args)
        if name == "unity_audit_module":
            return run_audit(args)
        if name == "unity_list_projects":
            return cmd_list_projects()
        elif name == "unity_use_project":
            return cmd_use_project(args.get("project", ""))
        elif name == "unity_ping":
            r = UP.call("ping")
            if not r.get("ok"):
                return f"❌ Unity 未连接: {r.get('error', r.get('message', r))}"
            proj = os.path.basename((r.get("projectPath") or "").rstrip("\\/"))
            where = f" | 工程: {proj}" if proj else ""
            checks = _version_health(r.get("projectPath") or UP.project_path, r)
            warnings = "".join(("\nℹ " if item.get("severity") == "info" else "\n⚠ ") + item["message"] for item in checks["warnings"])
            return f"✅ pong | PID: {r.get('processId', '?')}{where} | MCP {SERVER_VERSION}{warnings}"
        elif name == "unity_status":
            r = UP.call("status")
            return json.dumps({"ok": bool(r.get("ok")), "state": r.get("message"), "error": r.get("error"),
                               "projectPath": r.get("projectPath") or UP.project_path, "bridge": bridge_health(r.get("projectPath") or UP.project_path)}, ensure_ascii=False)
        elif name == "unity_execute_code":
            # 首次调用要冷启动 Roslyn（245 个引用），实测可能远超 30s；
            # 超时会被报成「结果未知」，所以这里单独放宽到 120s
            r = UP.call("execute_code", args["code"], timeout_s=120.0)
            if r.get("ok"):
                return f"✅ 执行成功:\n{r.get('message', '(无输出)')}"
            return f"❌ 失败:\n{r.get('error', r.get('message', str(r)))}"
        elif name == "unity_select_asset":
            _unity_call("select_asset", args["asset_path"])
            return f"✅ 已选中: {args['asset_path']}"
        elif name == "unity_import_assets":
            r = _unity_call("import_assets", args["paths"])
            return f"✅ {r.get('message', 'done')}"
        elif name == "unity_refresh_asset_database":
            _unity_call("refresh_asset_database")
            return "✅ 已刷新"
        elif name == "unity_recompile_scripts":
            _unity_call("request_recompile")
            return "✅ 已触发"
        elif name == "unity_get_console_logs":
            c = str(args.get("count", 50))
            r = _unity_call("get_console_logs", c)
            return f"{r.get('message', r)}"
        elif name == "unity_clear_console":
            r = _unity_call("clear_console")
            return f"✅ {r.get('message', '已清空')}"
        elif name == "unity_get_selection":
            r = _unity_call("get_selection")
            return f"当前选中:\n{r.get('message', r)}"
        elif name == "unity_find_assets":
            r = _unity_call("find_assets", args["filter"])
            return f"{r.get('message', r)}"
        elif name == "unity_get_scene_graph":
            d = str(args.get("depth", 0))
            r = _unity_call("get_scene_graph", d)
            return f"{r.get('message', r)}"
        elif name == "unity_get_scene_roots":
            r = _unity_call("get_scene_roots")
            return f"{r.get('message', r)}"
        elif name == "unity_play_mode":
            r = _unity_call("play_mode", "")
            return f"{r.get('message', r)}"
        elif name == "unity_screenshot":
            t = args.get("target", "game")
            r = _unity_call("screenshot", t)
            m = str(r.get("message", r))
            if len(m) > 200:
                return f"✅ 截图成功（{len(m)} 字符 base64，已弃用，建议 screenshot_to_file）"
            return f"❌ {r.get('error', m)}"
        elif name == "unity_screenshot_to_file":
            spec = args.get("spec", "game|")
            r = _unity_call("screenshot_to_file", spec)
            return f"{r.get('message', r)}"
        elif name == "unity_subscribe":
            types = args.get("types", "all")
            r = _unity_call("subscribe", types)
            return f"{r.get('message', r)}"
        elif name == "unity_subscribe_status":
            r = _unity_call("subscribe_status", "")
            return f"{r.get('message', r)}"
        elif name == "unity_poll_events":
            spec = args.get("spec", "500|10")
            r = _unity_call("poll_events", spec)
            return f"{r.get('message', r)}"
        elif name == "unity_unsubscribe":
            r = _unity_call("unsubscribe", "")
            return f"{r.get('message', r)}"
        elif name in ADVANCED_MESSAGES:
            return run_advanced_tool(name, args)
        elif name in ("unity_cli", "unity_pipeline", "unity_pipeline_commands", "unity_pipeline_job"):
            return run_pipeline_tool(name, args)
        elif name == "unity_get_component":
            r = _unity_call("get_component", args["target"])
            return f"{r.get('message', r)}"
        elif name == "unity_set_property":
            r = UP.call("set_property", args["spec"])
            if not r.get("ok"):
                return f"❌ {r.get('error', r.get('message', str(r)))}"
            return f"{r.get('message', 'ok')}"
        elif name == "unity_get_prefab_structure":
            r = _unity_call("get_prefab_structure", args["asset_path"])
            return f"{r.get('message', r)}"
        else:
            return f"未知: {name}"
    except Exception as e:
        return f"❌ {e}"
    finally:
        if close_after:
            UP.close()


# ═══════════════ 配置安装（由 Unity 的 BridgeSetup 调用）═══════════════
def install_workbuddy_config(stable_script: str, python_exe: str) -> str:
    """把一条稳定的 xybridge 条目合并进 ~/.workbuddy-ai/mcp.json（幂等）。

    会清掉此前按工程生成的 xybridge_<工程名> 条目，只保留这一条。
    已存在条目的 command 会被沿用，避免把用户配好的解释器路径改掉。
    """
    cfg_dir = os.path.join(os.path.expanduser("~"), ".workbuddy-ai")
    cfg_path = os.path.join(cfg_dir, "mcp.json")

    data = {}
    if os.path.exists(cfg_path):
        try:
            with open(cfg_path, "r", encoding="utf-8") as f:
                data = json.load(f) or {}
        except Exception as e:
            return f"❌ 现有配置解析失败，未改动：{cfg_path}\n{e}"

    if not isinstance(data, dict):
        return f"❌ 现有配置根节点不是对象，未改动：{cfg_path}"

    servers = data.get("mcpServers")
    if servers is None:
        servers = data["mcpServers"] = {}
    if not isinstance(servers, dict):
        return f"❌ 现有配置的 mcpServers 不是对象，未改动：{cfg_path}"

    # 沿用已有 xybridge* 条目里的 command（用户可能指定了某个具体的解释器路径，
    # 例如 pyenv / venv 里的 python3），避免每次安装都把它改回 PATH 上的默认值
    for k, v in servers.items():
        if (k == "xybridge" or k.startswith("xybridge_")) and isinstance(v, dict):
            if v.get("command"):
                python_exe = v["command"]
                break

    removed = [k for k in list(servers) if k == "xybridge" or k.startswith("xybridge_")]
    for k in removed:
        del servers[k]

    servers["xybridge"] = {
        "command": python_exe,
        "args": [stable_script, "--transport=stdio"],
        "env": {"PYTHONIOENCODING": "utf-8", "PYTHONUTF8": "1"},
        "disabled": False,
    }

    os.makedirs(cfg_dir, exist_ok=True)
    with open(cfg_path, "w", encoding="utf-8") as f:
        json.dump(data, f, ensure_ascii=False, indent=2)
        f.write("\n")

    return (
        f"✅ 已写入 {cfg_path}\n"
        f"   条目: xybridge -> {stable_script}\n"
        f"   解释器: {python_exe}\n"
        f"   清理旧条目: {', '.join(removed) if removed else '无'}"
    )


def main(server_name: str = "yzjbridge"):
    global TOOLS
    # 启动时只做一次「报告」，不建立连接：Unity 可能还没起来，
    # 真正的连接推迟到第一次工具调用（UnitySocket.call 内自动 connect）。
    _inst, _err = resolve_target()
    if _inst:
        print(
            f"[YZJ-MCP:{server_name}] 启动, 目标实例: "
            f"{_inst.get('projectPath')} [{_endpoint(_inst)}], tools: {len(TOOLS)}",
            file=sys.stderr,
        )
    else:
        print(
            f"[YZJ-MCP:{server_name}] 启动, 未绑定目标"
            f"（存活实例 {len(list_instances())} 个）, tools: {len(TOOLS)}",
            file=sys.stderr,
        )

    while True:
        mid = None
        try:
            line = sys.stdin.readline()
            if not line:
                print(f"[YZJ-MCP:{server_name}] stdin closed, exiting", file=sys.stderr)
                break
            print(f"[YZJ-MCP:{server_name}] <<< {line.strip()[:120]}", file=sys.stderr)
            msg = json.loads(line.strip())
            mid = msg.get("id")
            m = msg.get("method", "")

            if m == "initialize":
                resp = json.dumps(
                    {
                        "jsonrpc": "2.0",
                        "id": mid,
                        "result": {
                            "protocolVersion": "2024-11-05",
                            "serverInfo": {"name": server_name, "version": SERVER_VERSION},
                            "capabilities": {"tools": {"listChanged": False}},
                        },
                    }
                )
                print(
                    f"[YZJ-MCP:{server_name}] >>> initialize ({len(resp)} bytes)",
                    file=sys.stderr,
                )
                sys.stdout.write(resp + "\n")
            elif m == "notifications/initialized":
                print(
                    f"[YZJ-MCP:{server_name}] <<< initialized notification",
                    file=sys.stderr,
                )
            elif m == "tools/list":
                payload = _get_tools_list_json()
                resp = '{"jsonrpc": "2.0", "id": ' + json.dumps(mid) + ', "result": ' + payload + "}"
                print(
                    f"[YZJ-MCP:{server_name}] >>> tools/list -> {len(TOOLS)} tools, {len(payload)} bytes",
                    file=sys.stderr,
                )
                sys.stdout.write(resp + "\n")
            elif m == "tools/call":
                tn = msg["params"]["name"]
                print(
                    f"[YZJ-MCP:{server_name}] >>> tools/call -> {tn}", file=sys.stderr
                )
                ta = msg["params"].get("arguments", {})
                txt = handle(tn, ta)
                sys.stdout.write(
                    json.dumps(
                        {
                            "jsonrpc": "2.0",
                            "id": mid,
                            "result": {"content": [{"type": "text", "text": txt}], "isError": getattr(txt, "is_error", False)},
                        }
                    )
                    + "\n"
                )
            else:
                print(
                    f"[YZJ-MCP:{server_name}] ??? unknown method: {m}", file=sys.stderr
                )
            sys.stdout.flush()
        except json.JSONDecodeError:
            continue
        except Exception as e:
            sys.stdout.write(
                json.dumps(
                    {
                        "jsonrpc": "2.0",
                        "id": mid,
                        "error": {"code": -32603, "message": str(e)},
                    }
                )
                + "\n"
            )
            sys.stdout.flush()

    UP.close()


if __name__ == "__main__":
    # MCP stdio 始终使用 UTF-8，避免 Windows 本地代码页使中文日志解码失败。
    for _stream in (sys.stdin, sys.stdout, sys.stderr):
        if hasattr(_stream, "reconfigure"):
            _stream.reconfigure(encoding="utf-8")
    group = "all"
    transport = "stdio"
    port = 3100
    install_config = False
    for a in sys.argv[1:]:
        if a.startswith("--group="):
            group = a.split("=", 1)[1]
        elif a.startswith("--transport="):
            transport = a.split("=", 1)[1]
        elif a.startswith("--port="):
            port = int(a.split("=", 1)[1])
        elif a.startswith("--project="):
            _PROJECT_ARG = a.split("=", 1)[1].strip()
        elif a == "--install-config":
            install_config = True

    if install_config:
        # 由 Unity 的 BridgeSetup 调用：把稳定条目写进 WorkBuddy 的 mcp.json
        exe = os.environ.get("XYBRIDGE_PYTHON") or sys.executable
        print(install_workbuddy_config(os.path.abspath(__file__), exe))
        sys.exit(0)

    name_map = {
        "core": "xybridge-core",
        "assets": "xybridge-assets",
        "scene": "xybridge-scene",
        "events": "xybridge-events",
        "shader": "xybridge-shader",
        "inspect": "xybridge-inspect",
    }
    if transport != "stdio":
        print(
            f"[YZJ-MCP] 不再支持 transport={transport}；请使用 --transport=stdio",
            file=sys.stderr,
        )
        sys.exit(2)

    if group in TOOL_GROUPS:
        names = TOOL_GROUPS[group]
        TOOLS = [t for t in ALL_TOOLS if t["name"] in names]
        sname = name_map.get(group, "xybridge")
        print(
            f"[YZJ-MCP] 分组: {group} ({len(TOOLS)} tools), 传输: {transport}",
            file=sys.stderr,
        )
        main(sname)
    else:
        print(f"[YZJ-MCP] 全量模式, 传输: {transport}", file=sys.stderr)
        main("xybridge")
