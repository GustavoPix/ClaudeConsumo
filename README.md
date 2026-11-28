# Claude Consumo

Widget para a barra de tarefas do Windows que fica ao lado do relógio e mostra, em tempo real, o consumo do seu plano do Claude: a **sessão de 5 horas** e o **limite semanal**.

![Widget na barra de tarefas](docs/preview.png)

| Trabalhando (sessão ativa) | Dormindo (sem sessão) |
| :---: | :---: |
| ![Clawd trabalhando](docs/clawd_working.gif) | ![Clawd dormindo](docs/clawd_sleeping.gif) |

## Funcionalidades

- **Layout em grid** ao lado do relógio:

  ```
  ┌───────┬──────────────┐
  │       │ 5h  ▬▬▬  57% │
  │ Clawd ├──────────────┤
  │       │ sem ▬▬▬  28% │
  └───────┴──────────────┘
  ```

- **Mascote animado**: o Clawd digita no notebook enquanto há uma sessão de 5h ativa e dorme quando não há.
- **Tooltip ao passar o mouse**: mostra o horário de reset da sessão de 5h e do limite semanal, com contagem regressiva.
  > Sessão (5h): 57% usado — Reseta às 23:00 (em 3h 05min)
  > Semanal: 28% usado — Reseta dom., 29/11 às 19:00 (em 23h 05min)
- **Cores por nível**: a barra fica laranja normalmente, âmbar a partir de 50% e vermelha a partir de 80%.
- **Atualização automática** a cada 60 s. Um clique atualiza na hora.
- **Menu do botão direito**: Atualizar agora, Iniciar com o Windows, Sair.
- Acompanha o **tema claro/escuro** do Windows, se adapta ao **DPI** e se esconde em jogos de tela cheia e no modo apresentação.
- Roda em **instância única**, sem ícone na barra e sem roubar o foco.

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

Para abrir junto com o Windows, clique com o botão direito no widget e marque **Iniciar com o Windows**.

> Para atualizar uma instalação existente, feche o widget (botão direito → Sair) antes de rodar o `dotnet publish` de novo.

## Como funciona

1. Lê o token OAuth que o Claude Code guarda em `%USERPROFILE%\.claude\.credentials.json` (ou em `%CLAUDE_CONFIG_DIR%`).
2. Consulta `https://api.anthropic.com/api/oauth/usage`, o mesmo endpoint usado pelo comando `/usage` do Claude Code, que retorna a utilização e o horário de reset de cada janela.
3. Quando o token expira, executa `claude auth status` em segundo plano. Isso faz o próprio Claude Code renovar o login. **O app nunca grava o arquivo de credenciais** e nenhuma informação sai da sua máquina, a não ser a chamada à API da Anthropic.

O Clawd fica no estado "trabalhando" quando a janela de 5h tem um reset futuro e utilização acima de zero.

## Estrutura

```
art/
  clawd.lua                 # script do Aseprite que desenha os sprites
  clawd_*.aseprite          # arquivos-fonte dos sprites
docs/                       # imagens do README
src/ClaudeConsumo/
  Assets/clawd_*.png        # sprite sheets (4 quadros de 24×20)
  MainWindow.xaml(.cs)      # widget: layout, animação, posição e tooltip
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

## Aviso

Este é um projeto pessoal, sem afiliação com a Anthropic. O endpoint de uso não é uma API pública documentada e pode mudar sem aviso. Clawd é o mascote do Claude Code.
