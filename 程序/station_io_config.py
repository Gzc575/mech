"""Create solution-local PLC settings and provision the matching native Viz IO route."""
import copy
import hashlib
import importlib.util
import ipaddress
import json
import math
import os
from pathlib import Path
import sys
import tempfile
import time

sys.path.insert(0, str(Path(__file__).resolve().parent))
from scene_project_reader import document, project_file
from viz_io_names import inspect_points, project_write_lock
from workstation_panel import WorkstationPanel


AB_FIELDS = ("di_tag", "do_tag", "heartbeat_tag")
SIEMENS_FIELDS = ("rack", "slot", "db_number", "di_start_byte", "di_length",
                  "do_start_byte", "do_length", "heartbeat_byte", "heartbeat_bit")


def native_config(suite):
    src = Path(suite) / "Communication Component" / "src"
    if not (src / "plc_io_service" / "plc_config.py").is_file():
        raise ValueError("当前 Mech-Mind 版本没有原生 PLC IO 配置组件。")
    sys.path.insert(0, str(src))
    from plc_io_service import plc_config
    return plc_config


def read_config(path):
    data = json.loads(path.read_text(encoding="utf-8-sig"))
    if not isinstance(data, dict):
        raise ValueError("PLC 配置必须是 JSON 对象。")
    return data


def existing_plc_config(root):
    canonical = root / "io" / "plc_io_config.json"
    legacy = canonical.parent / "io_map" / canonical.name
    if not canonical.exists() and legacy.is_file():
        raw = read_config(legacy)
        kind = raw.get("plc_type")
        if kind in ("ab", "siemens") and isinstance(raw.get(kind), dict):
            return legacy
    return canonical


def mapping_candidates(folder):
    return sorted(path for path in folder.glob("*.json") if path.name.casefold() != "plc_io_config.json")


def mapping_folder(config_path):
    parent = Path(config_path).parent
    return parent if parent.name.casefold() == "io_map" else parent / "io_map"


def validate(raw, suite):
    kind = raw.get("plc_type")
    if kind not in ("ab", "siemens"):
        raise ValueError("PLC 类型须为 Allen-Bradley 或 Siemens。")
    fields = raw.get(kind)
    if not isinstance(fields, dict):
        raise ValueError("缺少 PLC 的连接参数。")
    ip = ipaddress.IPv4Address(str(fields.get("ip", "")).strip())
    if ip.is_unspecified or ip.is_multicast or str(ip) == "255.255.255.255":
        raise ValueError("请输入控制器的单播 IPv4 地址。")
    required = AB_FIELDS if kind == "ab" else SIEMENS_FIELDS
    missing = [key for key in required if not str(fields.get(key, "")).strip()]
    if missing:
        raise ValueError("缺少字段：" + "、".join(missing))
    if kind == "ab" and len({str(fields[key]).strip().casefold() for key in AB_FIELDS}) != 3:
        raise ValueError("DI、DO 和心跳需分别使用不同标签。")
    notes = []
    module = native_config(suite)
    normalized = module.normalize_config(raw, notes)
    issues = notes + module.validate_config(normalized)
    section = normalized[kind]
    interval = section["heartbeat_interval"]
    if not math.isfinite(interval) or interval < 0:
        issues.append("心跳间隔应为非负有限值。")
    if kind == "siemens" and (section["rack"] < 0 or section["slot"] < 0):
        issues.append("机架和槽号不能为负数。")
    if issues:
        raise ValueError("；".join(issues))
    for key in ("version", "service_name", "plc_type"):
        raw[key] = normalized[key]
    fields.update(section)
    return raw


def solution(request):
    root = Path(request["root"]).resolve(strict=True)
    if not (root / ".msoln").is_file():
        raise ValueError("请选择直接包含 .msoln 的方案目录。")
    io = root / "io"
    maps = io / "io_map"
    path = existing_plc_config(root)
    if any(item.is_symlink() or item.resolve() != item for item in (io, maps, path)):
        raise ValueError("IO 目录或配置文件指向方案外部。")
    return root, path, maps


def fingerprint(content):
    return hashlib.sha256(content).hexdigest() if content is not None else ""


def save_file(path, raw, expected):
    path.parent.mkdir(parents=True, exist_ok=True)
    with project_write_lock(path):
        previous = path.read_bytes() if path.exists() else None
        if fingerprint(previous) != expected:
            raise ValueError("配置文件已被其他程序修改，请关闭表单后重新读取。")
        with tempfile.NamedTemporaryFile(mode="w", encoding="utf-8", dir=path.parent,
                                         delete=False) as handle:
            stage = Path(handle.name)
            try:
                json.dump(raw, handle, ensure_ascii=False, indent=2, allow_nan=False)
                handle.write("\n")
            except Exception:
                handle.close()
                stage.unlink()
                raise
        try:
            if previous is not None:
                with tempfile.NamedTemporaryFile(prefix=path.name + ".", suffix=".bak",
                                                 dir=path.parent, delete=False) as backup:
                    backup.write(previous)
            os.replace(stage, path)
        finally:
            if stage.exists():
                stage.unlink()


def viz_info(root):
    name = document(root / ".msoln").get("viz_project")
    path = project_file(root, name, ".viz") if name else None
    if not path:
        return "", []
    data = document(path)
    address = str((data.get("robot_server") or {}).get("ip") or "").strip()
    points = {(row["kind"], row["port"]): row for _, _, row in inspect_points(data)
              if row["port"] < 64}
    return address, sorted(points.values(), key=lambda row: (row["kind"], row["port"]))


def call(client, operation, params=None, timeout=3):
    raw = WorkstationPanel.bounded_call(client, operation, params or {}, timeout)
    return json.loads(raw.decode())


def require_ok(result):
    if not result.get("ok"):
        errors = result.get("errors") or []
        raise ValueError("；".join(str(item.get("message") or item.get("code")) for item in errors)
                         or result.get("message") or "原生工作站服务未完成请求。")
    return result


def path_is(actual, expected):
    return bool(actual) and os.path.normcase(os.path.abspath(actual)) == os.path.normcase(str(expected))


def hub_services(suite, request, path=""):
    """Read service registrations from the designated Mech-Mind Hub."""
    source = Path(suite) / "Communication Component" / "src"
    if not source.is_dir():
        raise ValueError("当前 Mech-Mind 安装目录缺少通信组件。")
    sys.path.insert(0, str(source))
    from unified_service.caller import HubCaller, ServiceCaller
    endpoint = WorkstationPanel.endpoints({"hub_address": request.get("hub_address"),
                                           "config_path": str(path)})[0]
    hub = HubCaller(endpoint)

    def services(kind):
        return call(hub, "serviceStatuses", {"filter": {"type": kind}}) or []

    def caller(row):
        return ServiceCaller(address=service_address(endpoint, row))

    return endpoint, services, caller


def service_address(endpoint, row):
    server = endpoint.rsplit(":", 1)[0]
    address = row["ip"]
    if address in ("127.0.0.1", "localhost", "0.0.0.0", "::"):
        address = server
    return address + ":" + str(row["port"])


def online_plc_identity(status):
    kind = status.get("plc_type")
    keys = ("ip", "di_tag", "do_tag", "heartbeat") if kind == "ab" else (
        "ip", "rack", "slot", "db_number", "di_start_byte", "di_length",
        "do_start_byte", "do_length", "heartbeat")
    if kind not in ("ab", "siemens") or any(status.get(key) is None for key in keys):
        raise ValueError("PLC 协议或在线参数不完整。")
    ipaddress.IPv4Address(status["ip"])
    return dict(plc_type=kind, **{key:status[key] for key in keys})


def center_service_sample(status):
    age = status.get("cache_age_ms")
    if status.get("connected") is not True:
        raise ValueError("PLC 服务未连接。")
    if status.get("cache_ok") is not True or type(age) not in (int, float) or not 0 <= age <= 1000:
        raise ValueError("PLC 没有有效读回或读回已过期。")
    return online_plc_identity(status)


def discover_center_plcs(suite, request):
    endpoint, services, caller = hub_services(suite, request)
    output = []
    for row in services("plc"):
        item = dict(name=row.get("name",""), address=service_address(endpoint,row),
                    hub_address=endpoint, ready=False)
        try:
            status = call(caller(row), "getPlcStatus")
            item.update(ip=status.get("ip"), plc_type=status.get("plc_type"),
                        cache_age_ms=status.get("cache_age_ms"))
            item.update(identity=center_service_sample(status),ready=True)
        except (ValueError, ConnectionError, OSError, TimeoutError) as exc:
            item["problem"] = str(exc)
        output.append(item)
    keys = [(item["name"],item["address"]) for item in output]
    for item,key in zip(output,keys):
        if not item["name"] or keys.count(key)!=1:
            item.update(ready=False,problem="PLC 服务身份不唯一。")
    return dict(hub=endpoint, devices=output)


def native_clients(suite, request, path):
    _, services, caller = hub_services(suite, request, path)
    centers = services("center_plc_io_config")
    if len(centers) != 1:
        raise ValueError("当前工作站未找到唯一的 Mech-Center PLC 配置服务。")
    center = caller(centers[0])
    active = require_ok(call(center, "getPlcConfig"))
    if not path_is(active.get("path"), path):
        raise ValueError("Mech-Center 正在使用其他方案。请先在 Viz 打开本方案并确认工作站。")
    return center, services, caller


def match_plc(actual, expected):
    kind = expected["plc_type"]
    section = expected[kind]
    if kind == "ab":
        target = dict(ip=section["ip"], di_tag=section["di_tag"], do_tag=section["do_tag"],
                      heartbeat=section["heartbeat_tag"])
    else:
        target = {key: section[key] for key in ("ip", "rack", "slot", "db_number",
                                                "di_start_byte", "di_length", "do_start_byte", "do_length")}
        target["heartbeat"] = "DB{}.DBX{}.{}".format(section["db_number"], section["heartbeat_byte"],
                                                    section["heartbeat_bit"])
    return actual.get("plc_type") == kind and all(actual.get(key) == value for key, value in target.items())


def native_plc_service(services, raw):
    candidates = [row for row in services("plc") if row.get("name") == raw["service_name"]]
    if len(candidates) != 1:
        raise ValueError("未找到当前方案的唯一 PLC 服务，请核对 Mech-Center。")
    return candidates[0]


def runtime_plc(services, caller, raw):
    return verify_plc_sample(call(caller(native_plc_service(services, raw)), "getPlcStatus"), raw)


def verify_plc_sample(status, raw):
    if not match_plc(status, raw):
        raise ValueError("正在运行的 PLC 服务使用其他配置，请在 Mech-Center 核对。")
    age = status.get("cache_age_ms")
    if not status.get("connected") or not status.get("cache_ok") or type(age) not in (int, float) or not 0 <= age <= 1000:
        raise ValueError("PLC 服务已启动，尚无有效 IO 读回。")
    return status


def connect_native(center, services, caller, raw):
    if not call(center, "getPlcServiceStatus").get("running"):
        require_ok(call(center, "startPlcService", timeout=10))
    deadline = time.monotonic() + 8
    while True:
        try:
            return runtime_plc(services, caller, raw)
        except ValueError as error:
            if time.monotonic() >= deadline or "其他配置" in str(error):
                raise
            time.sleep(0.3)


def build_map(module, base, raw, robot, rows, status):
    original = module.normalize(base)
    cfg = copy.deepcopy(original)
    cfg.update(mode="custom", plc_service=raw["service_name"], robot_ip=robot,
               on_plc_offline="error")
    if any(row.get("kind") not in ("DI", "DO") for row in rows):
        raise ValueError("绑定方向必须是 DI 或 DO。")
    caps = {"plc": {kind: status[kind + "_length"] for kind in ("di", "do")}}
    for kind in ("di", "do"):
        segments = module.segments_for(original, kind, caps)
        updates = {}
        for row in rows:
            if row["kind"] != kind.upper():
                continue
            try:
                virtual, physical = int(row["virtual"]), int(row["physical"])
            except (TypeError, ValueError):
                raise ValueError(f"请输入 {kind.upper()} 的 PLC 位号和 Viz 点号。") from None
            if not 0 <= virtual < module.MAX_VIRTUAL_BITS or not 0 <= physical < status[kind + "_length"]:
                raise ValueError(f"{kind.upper()} 点位越界：PLC {physical} → Viz {virtual}")
            if virtual in updates:
                raise ValueError(f"Viz {kind.upper()}{virtual} 重复绑定。")
            updates[virtual] = physical
        mapped = []
        for segment in segments:
            for offset in range(segment["count"]):
                virtual = segment["virtual"] + offset
                if virtual not in updates:
                    mapped.append(dict(virtual=virtual, count=1, source=segment["source"],
                                       **{"from": segment["from"] + offset}))
        mapped.extend(dict(virtual=virtual, count=1, source="plc", **{"from": physical})
                      for virtual, physical in updates.items())
        cfg[kind + "_map"] = sorted(mapped, key=lambda entry: entry["virtual"])
    errors, _ = module.validate(cfg)
    if errors:
        raise ValueError("；".join(error["message"] for error in errors))
    return cfg


def bind_viz(request, root, path, maps, suite, raw):
    robot, _ = viz_info(root)
    if not robot:
        raise ValueError("当前 Viz 工程没有已登记的机器人地址。")
    center, services, caller = native_clients(suite, request, path)
    candidates = [row for row in services("robot") if (row.get("other_info") or {}).get("ip") == robot
                  and not any((row.get("other_info") or {}).get(key) for key in ("simulate", "from_adapter"))]
    if len(candidates) != 1:
        raise ValueError("请在当前 Viz 工程建立对应控制器的原生通信，再应用 IO 映射。")
    client = caller(candidates[0])
    live = call(client, "getIoMap")
    target = Path(live.get("path") or ".")
    if target.parent != maps or not path_is(live.get("root"), maps) or target.suffix.lower() != ".json" or target.is_symlink():
        raise ValueError("机器人 IO 服务未绑定当前方案的 io/io_map 目录。")
    if live.get("overridden_by"):
        raise ValueError("当前 Viz 使用工程级 IO 覆盖，请先在 Viz 核对覆盖配置。")
    rows = request.get("rows") or []
    if not rows and not target.is_file():
        raise ValueError("请至少填写一组 PLC 位号与 Viz 点号。")
    status = connect_native(center, services, caller, raw)
    if rows:
        spec = importlib.util.spec_from_file_location("native_robot_io_map", Path(suite) /
                    "Communication Component/Robot_Server/src/robot/io/io_map.py")
        module = importlib.util.module_from_spec(spec)
        spec.loader.exec_module(module)
        cfg = build_map(module, live["config"], raw, robot, rows, status)
        live = require_ok(call(client, "setIoMap", dict(config=cfg, revision=live["revision"],
                          persist=True, source="GZC"), timeout=8))
        if not live.get("persisted") or not path_is(live.get("path"), target) or not target.is_file():
            raise ValueError("Viz 服务未确认写入当前方案。")
    panel = WorkstationPanel(client, candidates[0]["name"], live)
    prefix = "映射已保存" if rows else "已有映射"
    try:
        snapshot = panel.snapshot()
        if rows:
            hit = all(int(row["virtual"]) in snapshot["valid_" + row["kind"].lower() + "_ports"]
                      for row in rows)
        else:
            hit = any(seg["source"] == "plc" and seg["virtual"] in snapshot["valid_" + kind + "_ports"]
                      for kind in ("di", "do") for seg in snapshot["layout_segments"][kind])
        detail = "Viz 已读回 PLC 点位" if hit else prefix + "，Viz 暂无完整 PLC 读回"
    except Exception as error:
        detail = prefix + "，Viz 读回未确认：" + str(error)
    return dict(mapping=str(target), message=detail)


def run(request):
    action, suite = request["action"], request["suite"]
    if action == "list_center_plcs":
        return discover_center_plcs(suite, request)
    root, path, maps = solution(request)
    if action == "inspect":
        raw = {}
        revision = ""
        status = "缺少配置"
        problem = ""
        try:
            content = path.read_bytes()
            revision = fingerprint(content)
            raw = json.loads(content.decode("utf-8-sig"))
            if not isinstance(raw, dict):
                raw = {}
                raise ValueError("PLC 配置必须是 JSON 对象。")
            validate(copy.deepcopy(raw), suite)
            status = "配置有效"
        except FileNotFoundError:
            pass
        except Exception as error:
            status, problem = "配置待核对", str(error)
        try:
            _, points = viz_info(root)
        except Exception:
            points = []
        return dict(config=raw, state=status, problem=problem, path=str(path), revision=revision, points=points)
    if action in ("save", "test"):
        raw = request["config"]
        validate(raw, suite)
        if action == "save":
            save_file(path, raw, request.get("revision"))
            return dict(message="PLC 配置已保存", path=str(path), revision=fingerprint(path.read_bytes()))
        from plc_io_service.plc_io_backend import check_connection
        result = require_ok(check_connection(native_config(suite).normalize_config(raw)))
        status = result["status"]
        return dict(message="PLC 已读回 · DI {} 点 / DO {} 点".format(status["di_length"], status["do_length"]))
    if action == "read_online":
        selected = str(ipaddress.IPv4Address(request["config"]["ip"]))
        _, services, caller = native_clients(suite, request, path)
        matches = []
        for row in services("plc"):
            status = call(caller(row), "getPlcStatus")
            if status.get("ip") == selected and status.get("connected"):
                matches.append((row, status))
        if len(matches) != 1:
            raise ValueError("未找到该 IP 对应的唯一在线 PLC 服务。")
        row, status = matches[0]
        kind = status.get("plc_type")
        fields = dict(ip=selected)
        if kind == "ab":
            fields.update(di_tag=status["di_tag"], do_tag=status["do_tag"], heartbeat_tag=status["heartbeat"])
        elif kind == "siemens":
            fields.update({key: status[key] for key in SIEMENS_FIELDS if key not in ("heartbeat_byte","heartbeat_bit")})
            address = status["heartbeat"].split(".")
            fields.update(heartbeat_byte=int(address[1][3:]), heartbeat_bit=int(address[2]))
        else:
            raise ValueError("在线 PLC 协议没有对应的原生配置模板。")
        fields["heartbeat_interval"] = status.get("heartbeat_interval", 0)
        return dict(message="已读取在线 PLC 参数 · 核对后保存",
                    config=dict(plc_type=kind, service_name=row["name"], **{kind: fields}))
    raw = validate(read_config(path), suite)
    if action in ("status_native", "start_native"):
        center, services, caller = native_clients(suite, request, path)
        if action == "start_native":
            status = connect_native(center, services, caller, raw)
        else:
            if not call(center, "getPlcServiceStatus").get("running"):
                return dict(message="当前方案 PLC 服务未运行。")
            status = runtime_plc(services, caller, raw)
        return dict(message="当前方案 PLC 匹配 · {} · {} ms".format(status["ip"], status["cache_age_ms"]))
    if action == "bind":
        return bind_viz(request, root, path, maps, suite, raw)
    raise ValueError("未知的 IO 配置操作。")


if __name__ == "__main__":
    try:
        result = run(json.loads(Path(sys.argv[1]).read_text(encoding="utf-8-sig")))
        print(json.dumps(dict(type="result", **result), ensure_ascii=True))
    except Exception as error:
        print(json.dumps(dict(type="error", message=str(error)), ensure_ascii=True))
        sys.exit(1)
