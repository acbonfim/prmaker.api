"""0110: instalação em um comando + repositórios gerenciados pelo executor (skills/_tooling).

- prmake-skills.sh install: executor por padrão (PRMAKE_AGENT=0 pula; =1 é o comando antigo; executor já registrado não é
  refeito), oferta do GitHub (só com terminal e GitHub vazio no PRMake), dica do login do Claude Code;
- repos path: o que falta no mapa vai para o executor (repos ensure), com os códigos 0/3/4; executor antigo = erro de sempre;
- repos scan: gerenciado fica enquanto a pasta existe, sai quando a busca acha o clone da pessoa; a pasta dos gerenciados
  nunca é varrida;
- install.sh: Claude Code e gh que faltarem (PRMAKE_NO_DEPS=1 só avisa).

Tudo em HOME/PRMAKE_HOME/PRMAKE_AGENT_HOME temporários, com um PRMake falso local e um executor falso (script) — nada toca a
home real, o ~/.claude/settings.json real, o gh real nem serviços do sistema.

Rodar: python3 -m unittest discover -s tools/SkillTests -p 'test_install_repos_0110.py'
"""
import json
import os
import pty
import select
import socket
import subprocess
import tempfile
import threading
import time
import unittest
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer

HERE = os.path.dirname(os.path.abspath(__file__))
TOOL = os.path.join(HERE, "..", "..", "skills", "_tooling", "prmake-skills.sh")
INSTALL = os.path.join(HERE, "..", "..", "skills", "_tooling", "install.sh")

FAKE_AGENT = r"""#!/usr/bin/env bash
# executor falso: registra os comandos e responde como o prmake-agent 1.12
echo "$*" >> "$PRMAKE_AGENT_HOME/calls.log"
case "$1" in
  version) echo "${FAKE_VERSION:-1.12.0}" ;;
  register) mkdir -p "$PRMAKE_AGENT_HOME"; echo '{"token":"cred-exec"}' > "$PRMAKE_AGENT_HOME/config.json"; echo "máquina registrada" ;;
  install|doctor|status) echo ok ;;
  github)
    case "$2" in
      status) printf 'installed=1\nloggedIn=%s\nlogin=octocat\n' "${FAKE_GH_LOGGED:-1}" ;;
      connect) echo "   GitHub conectado no PRMake como @octocat (gh desta máquina)." ;;
    esac ;;
  repos)
    if [[ "${FAKE_OLD:-0}" == 1 ]]; then echo "prmake-agent — executor do PRMake"; exit 1; fi
    case "$2" in
      ensure)
        case "${FAKE_ENSURE:-ok}" in
          ok) d="$PRMAKE_HOME/repos/$3"; mkdir -p "$d/.git"; echo "PRMake: $3 não está nesta máquina — o executor está clonando em $PRMAKE_HOME/repos (clone parcial)…" >&2; echo "$d" ;;
          cloning) echo "PRMake: o clone de $3 continua em segundo plano — tente de novo em alguns minutos." >&2; exit 4 ;;
          ambiguous) echo "ERRO: mais de um clone de $3" >&2; exit 3 ;;
          denied) echo "ERRO: sem acesso a https://github.com/acme/$3.git" >&2; exit 2 ;;
        esac ;;
    esac ;;
esac
exit 0
"""


def free_port():
    s = socket.socket()
    s.bind(("127.0.0.1", 0))
    port = s.getsockname()[1]
    s.close()
    return port


class FakePrmake(BaseHTTPRequestHandler):
    connected = False
    agent_binary = b""

    def log_message(self, *a):
        pass

    def _json(self, code, body):
        data = json.dumps(body).encode()
        self.send_response(code)
        self.send_header("Content-Type", "application/json")
        self.send_header("Content-Length", str(len(data)))
        self.end_headers()
        self.wfile.write(data)

    def do_GET(self):
        p = self.path.split("?")[0]
        if p == "/api/v1/Skills":
            return self._json(200, {"toolVersion": "__PRMAKE_TOOL_VERSION__", "skills": []})
        if p == "/api/v1/Skills/config":
            return self._json(200, {"available": True, "settings": {"BranchStrategy": {"repositories": [
                {"match": "edv-solvace", "kind": "legacy"}, {"match": "revamp-*", "kind": "revamp"}]}}})
        if p == "/api/v1/Skills/tool":
            with open(TOOL, "rb") as f:
                data = f.read()
            self.send_response(200)
            self.send_header("Content-Length", str(len(data)))
            self.end_headers()
            self.wfile.write(data)
            return
        if p.startswith("/api/v1/ExecutionWorker/agent/"):
            self.send_response(200)
            self.send_header("Content-Length", str(len(FakePrmake.agent_binary)))
            self.end_headers()
            self.wfile.write(FakePrmake.agent_binary)
            return
        self._json(404, {"error": "nada aqui"})

    def do_POST(self):
        if self.path.startswith("/api/v1/GitHub/connection/check"):
            return self._json(200, {"connected": FakePrmake.connected, "login": "octocat" if FakePrmake.connected else None})
        self._json(404, {"error": "nada aqui"})


class Base(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        FakePrmake.agent_binary = FAKE_AGENT.encode()
        cls.port = free_port()
        cls.server = ThreadingHTTPServer(("127.0.0.1", cls.port), FakePrmake)
        threading.Thread(target=cls.server.serve_forever, daemon=True).start()

    @classmethod
    def tearDownClass(cls):
        cls.server.shutdown()

    def setUp(self):
        FakePrmake.connected = False
        self.tmp = tempfile.TemporaryDirectory(prefix="prmake-0110-")
        self.home = os.path.join(self.tmp.name, "home")
        self.prmake = os.path.join(self.home, ".prmake")
        self.agent_home = os.path.join(self.home, ".prmake-agent")
        self.bin = os.path.join(self.tmp.name, "bin")
        os.makedirs(self.bin)
        os.makedirs(os.path.join(self.home, ".claude"))
        # Claude Code falso (logado) primeiro no PATH: nada do Claude real roda
        self.stub("claude", '[[ "$1 $2" == "auth status" ]] && { echo "${FAKE_CLAUDE_AUTH:-Logged in}"; exit "${FAKE_CLAUDE_RC:-0}"; }; exit 0')

    def tearDown(self):
        self.tmp.cleanup()

    def stub(self, name, body):
        path = os.path.join(self.bin, name)
        with open(path, "w") as f:
            f.write("#!/usr/bin/env bash\n" + body + "\n")
        os.chmod(path, 0o755)

    def env(self, **extra):
        e = {k: v for k, v in os.environ.items() if not k.startswith("PRMAKE_") and k not in ("CLAUDE_CONFIG_DIR", "EDV_SOLVACE_DIR", "REVAMP_DIR")}
        e.update({"HOME": self.home, "USERPROFILE": self.home, "PRMAKE_HOME": self.prmake, "PRMAKE_AGENT_HOME": self.agent_home,
                  "PRMAKE_TOKEN": "tk-0110", "PRMAKE_API_BASE": "http://127.0.0.1:%d/api/v1" % self.port,
                  "PRMAKE_SKIP_MCP": "1", "PRMAKE_SKIP_GOVERNANCE": "1", "PRMAKE_REPOS_ROOTS": os.path.join(self.home, "repos"),
                  "PATH": self.bin + os.pathsep + os.environ["PATH"]})
        e.update(extra)
        return e

    def run_tool(self, *args, **extra):
        return subprocess.run(["bash", TOOL, *args], capture_output=True, text=True, env=self.env(**extra), timeout=120, stdin=subprocess.DEVNULL)

    def install_agent(self, registered=True):
        os.makedirs(os.path.join(self.agent_home, "bin"), exist_ok=True)
        path = os.path.join(self.agent_home, "bin", "prmake-agent")
        with open(path, "w") as f:
            f.write(FAKE_AGENT)
        os.chmod(path, 0o755)
        if registered:
            with open(os.path.join(self.agent_home, "config.json"), "w") as f:
                json.dump({"token": "cred-exec"}, f)

    def calls(self):
        p = os.path.join(self.agent_home, "calls.log")
        if not os.path.exists(p):
            return []
        with open(p) as f:
            return f.read().splitlines()

    def write_map(self, repos=None, ambiguous=None, missing=None):
        os.makedirs(self.prmake, exist_ok=True)
        with open(os.path.join(self.prmake, "repos.json"), "w") as f:
            json.dump({"version": 1, "repos": repos or {}, "ambiguous": ambiguous or {}, "missing": missing or []}, f)

    def read_map(self):
        with open(os.path.join(self.prmake, "repos.json")) as f:
            return json.load(f)

    def git_clone_dir(self, path, remote):
        os.makedirs(path)
        subprocess.run(["git", "init", "-q", path], check=True)
        subprocess.run(["git", "-C", path, "remote", "add", "origin", remote], check=True)


class InstallTests(Base):
    def test_default_installs_the_executor_when_missing(self):
        p = self.run_tool("install")
        self.assertEqual(0, p.returncode, p.stderr + p.stdout)
        calls = self.calls()
        self.assertIn("register", calls)
        self.assertIn("install", calls)
        self.assertIn("doctor", calls)
        self.assertIn("Instalando o executor do PRMake", p.stdout)

    def test_executor_already_registered_is_not_redone(self):
        self.install_agent()
        p = self.run_tool("install")
        self.assertEqual(0, p.returncode, p.stderr + p.stdout)
        self.assertIn("nada refeito", p.stdout)
        calls = self.calls()
        self.assertNotIn("register", calls)
        self.assertNotIn("install", calls)

    def test_agent_zero_skips_and_one_is_the_old_command(self):
        p = self.run_tool("install", PRMAKE_AGENT="0")
        self.assertEqual(0, p.returncode, p.stderr + p.stdout)
        self.assertEqual([], self.calls())
        self.assertIn("agent install", p.stdout)  # a dica de sempre
        self.install_agent()
        p = self.run_tool("install", PRMAKE_AGENT="1")
        self.assertEqual(0, p.returncode, p.stderr + p.stdout)
        # o comando antigo refaz tudo como antes: baixa, registra, liga o serviço e roda o doctor
        self.assertIn("register", self.calls())
        self.assertIn("install", self.calls())

    def test_without_terminal_github_is_only_a_hint(self):
        self.install_agent()
        p = self.run_tool("install")
        self.assertIn("Minhas integrações → GitHub", p.stdout)
        self.assertFalse(any(c.startswith("github connect") for c in self.calls()))
        FakePrmake.connected = True
        p = self.run_tool("install")
        self.assertIn("GitHub já conectado no PRMake (@octocat)", p.stdout)
        p = self.run_tool("install", PRMAKE_GITHUB="0")
        self.assertNotIn("GitHub", p.stdout)

    def run_in_tty(self, answer, **extra):
        """prmake-skills.sh install num pseudo-terminal (o /dev/tty da oferta do GitHub), respondendo `answer`."""
        pid, fd = pty.fork()
        if pid == 0:
            # como no instalador de verdade: stdin fora do terminal (curl | bash), o terminal só no /dev/tty
            os.dup2(os.open(os.devnull, os.O_RDONLY), 0)
            os.execvpe("bash", ["bash", TOOL, "install"], self.env(**extra))
        out, answered, deadline = b"", False, time.time() + 90
        while time.time() < deadline:
            r, _, _ = select.select([fd], [], [], 0.5)
            if fd in r:
                try:
                    chunk = os.read(fd, 4096)
                except OSError:
                    break
                if not chunk:
                    break
                out += chunk
                if not answered and b"[S/n]" in out:
                    os.write(fd, answer.encode() + b"\n")
                    answered = True
            elif os.waitpid(pid, os.WNOHANG) != (0, 0):
                break
        try:
            if os.waitpid(pid, os.WNOHANG) == (0, 0):
                os.kill(pid, 9)
                os.waitpid(pid, 0)
        except ChildProcessError:
            pass
        return out.decode("utf-8", "replace")

    def test_terminal_offers_github_with_confirmation(self):
        self.install_agent()
        out = self.run_in_tty("s")
        self.assertIn("Usar o GitHub desta máquina (@octocat, pelo gh) no PRMake?", out)
        self.assertIn("github connect", self.calls())
        self.assertIn("GitHub conectado no PRMake como @octocat", out)

    def test_terminal_no_keeps_github_untouched(self):
        self.install_agent()
        out = self.run_in_tty("n", FAKE_GH_LOGGED="0")
        self.assertIn("Entrar no GitHub agora pelo navegador", out)
        self.assertNotIn("github connect", self.calls())

    def test_claude_login_hint_only_when_logged_out(self):
        self.install_agent()
        p = self.run_tool("install")
        self.assertNotIn("Falta o login do Claude Code", p.stdout)
        p = self.run_tool("install", FAKE_CLAUDE_AUTH="Not logged in", FAKE_CLAUDE_RC="1")
        self.assertIn("Falta o login do Claude Code", p.stdout)


class ReposPathTests(Base):
    def test_missing_repository_goes_to_the_executor(self):
        self.install_agent()
        self.write_map()
        p = self.run_tool("repos", "path", "revamp-alpha")
        self.assertEqual(0, p.returncode, p.stderr)
        self.assertEqual(os.path.join(self.prmake, "repos", "revamp-alpha"), p.stdout.strip())
        self.assertIn("repos ensure revamp-alpha --wait 90", self.calls())

    def test_codes_of_the_executor_are_kept(self):
        self.install_agent()
        self.write_map()
        self.assertEqual(4, self.run_tool("repos", "path", "x", FAKE_ENSURE="cloning").returncode)
        self.assertEqual(3, self.run_tool("repos", "path", "x", FAKE_ENSURE="ambiguous").returncode)
        p = self.run_tool("repos", "path", "x", FAKE_ENSURE="denied")
        self.assertEqual(2, p.returncode)
        self.assertTrue(p.stderr.startswith("ERRO: sem acesso"), p.stderr)  # o motivo vem primeiro (prmake-plan usa a 1ª linha)

    def test_old_executor_or_switched_off_keeps_the_old_error(self):
        self.install_agent()
        self.write_map()
        p = self.run_tool("repos", "path", "revamp-alpha", FAKE_OLD="1")
        self.assertEqual(2, p.returncode)
        self.assertIn("não está no mapa desta máquina", p.stderr)
        before = len(self.calls())
        p = self.run_tool("repos", "path", "revamp-alpha", PRMAKE_MANAGED_REPOS="0")
        self.assertEqual(2, p.returncode)
        self.assertEqual(before, len(self.calls()))  # desligado: nem chama o executor

    def test_mapped_repository_never_calls_the_executor(self):
        self.install_agent()
        mine = os.path.join(self.home, "repos", "revamp-alpha")
        os.makedirs(os.path.join(mine, ".git"))
        self.write_map({"revamp-alpha": {"path": mine, "source": "manual", "confirmed": True}})
        p = self.run_tool("repos", "path", "alpha")
        self.assertEqual(mine, p.stdout.strip())
        self.assertEqual([], self.calls())

    def test_managed_folder_gone_is_cloned_again(self):
        self.install_agent()
        gone = os.path.join(self.prmake, "repos", "revamp-alpha")
        self.write_map({"revamp-alpha": {"path": gone, "source": "managed", "confirmed": True}})
        p = self.run_tool("repos", "path", "revamp-alpha")
        self.assertEqual(0, p.returncode, p.stderr)
        self.assertIn("repos ensure revamp-alpha --wait 90", self.calls())


class ReposScanTests(Base):
    def test_managed_entry_stays_until_the_person_has_a_clone(self):
        managed = os.path.join(self.prmake, "repos", "revamp-alpha")
        self.git_clone_dir(managed, "https://github.com/acme/revamp-alpha.git")
        self.write_map({"revamp-alpha": {"path": managed, "kind": "revamp", "source": "managed", "confirmed": True}})
        os.makedirs(os.path.join(self.home, "repos"))

        p = self.run_tool("repos", "scan", "--quiet")
        self.assertEqual(0, p.returncode, p.stderr)
        m = self.read_map()
        self.assertEqual("managed", m["repos"]["revamp-alpha"]["source"])
        self.assertNotIn("revamp-*", m["missing"])
        self.assertIn("1 gerenciado(s) pelo executor", self.run_tool("repos", "summary").stdout)
        self.assertIn("(gerenciado pelo executor)", self.run_tool("repos").stdout)

        # a pessoa clonou: o clone dela vence
        mine = os.path.join(self.home, "repos", "revamp-alpha")
        self.git_clone_dir(mine, "git@github.com:acme/revamp-alpha.git")
        self.run_tool("repos", "scan", "--quiet")
        m = self.read_map()
        self.assertEqual("scan", m["repos"]["revamp-alpha"]["source"])
        self.assertEqual(os.path.realpath(mine), os.path.realpath(m["repos"]["revamp-alpha"]["path"]))

    def test_managed_folder_is_never_scanned_and_gone_managed_leaves(self):
        managed = os.path.join(self.prmake, "repos", "revamp-beta")
        self.git_clone_dir(managed, "https://github.com/acme/revamp-beta.git")
        gone = os.path.join(self.prmake, "repos", "revamp-gone")
        self.write_map({"revamp-gone": {"path": gone, "source": "managed", "confirmed": True}})
        # mesmo com a pasta dos gerenciados entre as raízes, o clone de lá não vira "scan"
        p = self.run_tool("repos", "scan", "--quiet", PRMAKE_REPOS_ROOTS=self.prmake)
        self.assertEqual(0, p.returncode, p.stderr)
        m = self.read_map()
        self.assertNotIn("revamp-beta", m["repos"])
        self.assertNotIn("revamp-gone", m["repos"])


class InstallShTests(Base):
    def test_missing_claude_and_gh_with_no_deps_only_warn(self):
        os.remove(os.path.join(self.bin, "claude"))
        # PATH sem claude nem gh (mas com jq/curl/git do sistema)
        path = self.bin + os.pathsep + "/usr/bin:/bin:/usr/sbin:/sbin"
        for tool in ("jq", "python3", "git", "curl", "unzip"):
            real = subprocess.run(["bash", "-c", "type -P " + tool], capture_output=True, text=True).stdout.strip()
            if real and not os.path.exists(os.path.join(self.bin, tool)):
                os.symlink(real, os.path.join(self.bin, tool))
        self.install_agent()
        p = subprocess.run(["bash", INSTALL], capture_output=True, text=True, timeout=180, stdin=subprocess.DEVNULL,
                           env=self.env(PATH=path, PRMAKE_NO_DEPS="1"))
        self.assertEqual(0, p.returncode, p.stderr + p.stdout)
        self.assertIn("Claude Code não encontrado (PRMAKE_NO_DEPS=1", p.stderr)
        if not subprocess.run(["bash", "-c", "PATH=%s type -P gh" % path], capture_output=True).stdout.strip():
            self.assertIn("GitHub CLI (gh) não encontrado (PRMAKE_NO_DEPS=1", p.stderr)
        self.assertIn("Falta o Claude Code nesta máquina", p.stdout)

    def test_everything_present_installs_nothing_extra(self):
        self.stub("gh", "exit 0")
        self.install_agent()
        p = subprocess.run(["bash", INSTALL], capture_output=True, text=True, timeout=180, stdin=subprocess.DEVNULL, env=self.env())
        self.assertEqual(0, p.returncode, p.stderr + p.stdout)
        self.assertNotIn("Instalando o Claude Code", p.stdout)
        self.assertNotIn("GitHub CLI", p.stdout + p.stderr)
        self.assertIn("nada refeito", p.stdout)


if __name__ == "__main__":
    unittest.main()
