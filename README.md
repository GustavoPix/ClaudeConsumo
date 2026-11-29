# Claude Consumo

Widget incorporado à barra de tarefas do Windows (à direita, ao lado do relógio, ou à esquerda) que mostra, em tempo real, o consumo do seu plano do Claude: a **sessão de 5 horas** e o **limite semanal**.

![Widget na barra de tarefas](docs/preview.png)

| Trabalhando | Parado | Aguardando resposta | Dormindo |
| :---: | :---: | :---: | :---: |
| ![Clawd trabalhando](docs/clawd_working.gif) | ![Clawd parado](docs/clawd_idle.gif) | ![Clawd aguardando](docs/clawd_waiting.gif) | ![Clawd dormindo](docs/clawd_sleeping.gif) |

## Funcionalidades

- **Incorporado à barra de tarefas**: o widget é uma janela filha da barra, então some junto quando ela se oculta automaticamente, acompanha a barra se ela estiver no topo e fica atrás de apps em tela cheia.
- **Posição à esquerda ou à direita**: botão direito → Posição na barra de tarefas. À esquerda, ele fica depois do botão de Widgets (clima) do Windows 11, se estiver ligado. A escolha fica em `%LOCALAPPDATA%\ClaudeConsumo\settings.json`.
- **Layout em grid**:

  ```
  ┌───────┬──────────────┐
  │       │ 5h  ▬▬▬  57% │
  │ Clawd ├──────────────┤
  │       │ sem ▬▬▬  28% │
  └───────┴──────────────┘
  ```

- **Mascote animado** que acompanha o que o Claude Code está fazendo (veja [Estados do Clawd](#estados-do-clawd)).
- **Tooltip ao passar o mouse**: mostra o horário de reset da sessão de 5h e do limite semanal, com contagem regressiva.
  > Sessão (5h): 57% usado — Reseta às 23:00 (em 3h 05min)
  > Semanal: 28% usado — Reseta dom., 29/11 às 19:00 (em 23h 05min)
- **Cores por nível**: a barra fica laranja normalmente, âmbar a partir de 50% e vermelha a partir de 80%.
- **Atualização automática** a cada 10 min, com um clique atualizando na hora (no máximo uma vez a cada 2 min). A API de uso tem um limite de consultas apertado e compartilhado com o próprio Claude Code (CLI, app desktop e sessões remotas no mesmo login). Por isso o widget:
  - aproveita o uso que o Claude Code já consultou (`cachedUsageUtilization` em `~/.claude.json`), sem gastar consulta;
  - salva o último resultado em `%LOCALAPPDATA%\ClaudeConsumo\state.json`, para que reiniciar não gere consulta extra;
  - ao receber 429, mantém os últimos dados e espera 10, 20 e até 30 min antes de tentar de novo.
- **Menu do botão direito**: Atualizar agora, Iniciar com o Windows, Avisar quando o Claude pedir permissão, Posição na barra de tarefas (Esquerda/Direita), Sair.
- Acompanha o **tema claro/escuro** do Windows e se adapta ao **DPI**. Se o Explorer reiniciar, o widget volta sozinho para a nova barra.
- Roda em **instância única**, sem ícone na barra e sem roubar o foco.

## Estados do Clawd

| Estado | Quando |
| --- | --- |
| **Trabalhando** (digitando no notebook) | Alguma sessão do Claude Code está gerando resposta ou rodando uma ferramenta, ou houve atividade há menos de 1 min. |
| **Parado** (piscando e bocejando) | A última atividade foi entre 1 e 30 min atrás. |
| **Aguardando resposta** (com `!?`) | O Claude está esperando você: uma pergunta (`AskUserQuestion`), aprovação de plano (`ExitPlanMode`) ou um pedido de permissão. |
| **Dormindo** (Zzz) | Nenhuma atividade há mais de 30 min. |

O tooltip também mostra o estado, por exemplo "Parado há 12 min" ou "Claude aguarda sua resposta em MeuProjeto".

### Como a atividade é detectada

O widget lê os transcripts que o Claude Code grava em `%USERPROFILE%\.claude\projects\**\*.jsonl` (uma linha por mensagem) a cada 2 s, olhando só a data de modificação e a última mensagem de cada sessão. Funciona para o CLI e para as sessões do app desktop.

Pedidos de **permissão** não ficam registrados no transcript. Para detectá-los, o widget usa um hook `Notification` do Claude Code (eventos `permission_prompt` e `elicitation_dialog`). Ative em **botão direito → Avisar quando o Claude pedir permissão**, ou pelo terminal:

```powershell
.\dist\ClaudeConsumo.exe --install-hook
```

Isso adiciona ao `~/.claude/settings.json` (com backup em `settings.json.claudeconsumo.bak`) um hook que executa `ClaudeConsumo.exe --hook`. Esse modo só grava um aviso em `%LOCALAPPDATA%\ClaudeConsumo\waiting` e termina; o aviso some assim que a sessão volta a escrever no transcript. Para remover, desmarque o item no menu ou rode `--uninstall-hook`.

Limitações:

- Depois que você aprova uma permissão, o Clawd continua com `!?` até a ferramenta terminar e o transcript ser atualizado.
- Sem o hook, um pedido de permissão aparece como "trabalhando".

## Requisitos

- Windows 10/11
- [.NET 10 SDK](https://dotnet.microsoft.com/download) (para compilar)
- [Claude Code](https://docs.claude.com/claude-code) instalado e logado com uma conta Claude (Pro/Max)

## Instalação

```powershell
git clone https://github.com/GustavoPix/ClaudeConsumo.git
```

```powershell
cd ClaudeConsumo
```

```powershell
dotnet publish src\ClaudeConsumo -c Release -o dist
```

```powershell
.\dist\ClaudeConsumo.exe
```

### Como abrir

- **Menu Iniciar:** procure por **Claude Consumo**. O atalho é criado na primeira vez que o widget abre.
- **Executável:** `dist\ClaudeConsumo.exe`.

### Iniciar com o Windows

Clique com o botão direito no widget e marque **Iniciar com o Windows**, ou rode:

```powershell
.\dist\ClaudeConsumo.exe --enable-startup
```

Isso cria uma tarefa **ClaudeConsumo** no Agendador de Tarefas, disparada no logon com 10 s de atraso para a barra de tarefas já estar pronta. Também mantém uma entrada em `HKCU\...\CurrentVersion\Run` como reserva. A tarefa é o mecanismo principal porque o Windows pode pular entradas da chave `Run` no login. Como o app é de instância única, os dois mecanismos nunca abrem duas cópias.

Para desligar, desmarque o item no menu ou rode `--disable-startup`.

> Para atualizar uma instalação existente, feche o widget (botão direito → Sair) antes de rodar o `dotnet publish` de novo.

## Como funciona

1. Lê o token OAuth que o Claude Code guarda em `%USERPROFILE%\.claude\.credentials.json` (ou em `%CLAUDE_CONFIG_DIR%`).
2. Consulta `https://api.anthropic.com/api/oauth/usage`, o mesmo endpoint usado pelo comando `/usage` do Claude Code, que retorna a utilização e o horário de reset de cada janela.
3. Quando o token expira, executa `claude auth status` em segundo plano. Isso faz o próprio Claude Code renovar o login. **O app nunca grava o arquivo de credenciais** e nenhuma informação sai da sua máquina, a não ser a chamada à API da Anthropic.

O estado do Clawd vem dos transcripts locais do Claude Code (veja [Estados do Clawd](#estados-do-clawd)), não da API.

## Estrutura

```
art/
  clawd.lua                 # script do Aseprite que desenha os sprites
  clawd_*.aseprite          # arquivos-fonte dos sprites
docs/                       # imagens do README
src/ClaudeConsumo/
  Assets/clawd_*.png        # sprite sheets (quadros de 24×20)
  Assets/clawd_*.json       # duração de cada quadro (exportado pelo Aseprite)
  Program.cs                # entrada: widget, --hook, --install-hook, --uninstall-hook
  TaskbarWidget.xaml(.cs)   # conteúdo do widget: layout, animação, tooltip e menu
  TaskbarHost.cs            # hospeda o widget como janela filha da barra e o posiciona
  AppSettings.cs            # preferências (posição esquerda/direita)
  ActivityMonitor.cs        # estado do Clawd a partir dos transcripts do Claude Code
  HookBridge.cs             # hook Notification (pedidos de permissão) e sua instalação
  UsageService.cs           # leitura do token e consulta à API de uso
  Native.cs                 # interop Win32 (barra de tarefas, estilos de janela)
```

## Sprites

Os sprites são gerados por script no [Aseprite](https://www.aseprite.org/). Para editar, altere `art/clawd.lua` e rode:

```powershell
& "C:\Program Files (x86)\Steam\steamapps\common\Aseprite\Aseprite.exe" -b --script-param art="$PWD\art" --script-param assets="$PWD\src\ClaudeConsumo\Assets" --script art\clawd.lua
```

## Diagnóstico

Defina a variável `CLAUDECONSUMO_DEBUG=1` antes de abrir o app para gravar um log em `%TEMP%\ClaudeConsumo.log`, com a posição da barra de tarefas, o resultado das consultas e os erros.

| Sintoma | Causa provável |
| --- | --- |
| `!` no lugar das porcentagens | Sem login no Claude Code. Rode `claude` e faça login. |
| `--%` | A API ainda não respondeu ou está sem conexão. Passe o mouse para ver o motivo. |
| Widget fora do lugar | Barra de tarefas vertical ou em outro monitor. O widget usa a barra principal. |
| À esquerda, por cima de ícones | Com os ícones da barra alinhados à esquerda, o widget fica depois do botão Iniciar e pode cobrir ícones fixados. Use a posição Direita. |

## Aviso

Este é um projeto pessoal, sem afiliação com a Anthropic. O endpoint de uso não é uma API pública documentada e pode mudar sem aviso. Clawd é o mascote do Claude Code.
