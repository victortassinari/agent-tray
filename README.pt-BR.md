# Agent Tray

[English](README.md)

Um ícone ao lado do relógio para todos os seus agentes de código, no Windows, no macOS e no Linux. O Agent Tray deixa à mão os terminais do Claude Code,
Codex, opencode, Grok, Antigravity e Qwen Code, esconde sem parar, traz cada um de volta para a própria conversa depois de reiniciar e dá a você uma pasta
de agentes pessoais, que só gastam tokens quando alguém fala com eles.

![Agent Tray com dois agentes e quatro terminais, em grupos](docs/images/window.png)

## O que faz

- **Acha as suas sessões.** Todo terminal de agente aberto aparece pelo nome, com o estado: trabalhando, pronto ou esperando você.
- **Esconde terminais.** Os novos já começam escondidos, e qualquer janela some ou volta com um clique, ou todas de uma vez. A sessão continua.
- **Sobrevive a um reinício.** Os terminais que estavam abertos voltam, cada um na sua conversa, mesmo com vários na mesma pasta. Os que
  tinham trabalho em andamento são mandados continuar, e você fica sabendo como foi.
- **Economiza memória.** Um terminal sem uso hiberna, e uma mensagem ou um clique traz de volta de onde parou. Nunca com algo rodando nele.
- **Várias contas, se você quiser.** Com o [claude-swap](https://github.com/realiti4/claude-swap), cada terminal ou agente tem a sua conta e volta nela.
- **No navegador.** O [painel web](docs/web-panel.md) tem tudo, inclusive os terminais, e funciona no celular. Ele só escuta no próprio computador.
- **Servidores sem tela.** Instale num VPS e controle pela janela do seu computador, por SSH: nada é aberto para a internet.
- **Outros computadores.** Um terminal também pode rodar num servidor, por SSH, com o agente instalado lá.
- **Agentes.** Cada agente é uma pasta com regras, skills, modelo e permissões próprias. Enquanto espera, não há processo: um pedido o acorda, ele retoma
  a conversa, responde e volta a dormir.
- **WhatsApp e Telegram.** Com o [whatsapp-agent-courier](https://github.com/victortassinari/whatsapp-agent-courier), você escolhe qual agente, ou qual
  terminal aberto do Claude Code, responde cada grupo ou pessoa. Esperar não gasta tokens. O que parar pedindo aprovação pode perguntar a você por lá, e você aprova ou nega por mensagem.
- **Atendimento.** Um agente pode falar com desconhecidos sem tocar no seu computador: sem arquivos, sem comandos, uma conversa separada para cada pessoa
  e limites por dia.
- **Rotinas.** Um agente ou um terminal pode [fazer algo sozinho](docs/routines.md) num horário ou a cada tantos minutos, com um modelo pequeno ou um script que olha antes, e só
  fala quando houver algo a dizer.
- **Grupos e navegadores.** Separe as sessões em grupos, como Pessoal ou Trabalho. Um agente ou um grupo pode ter um perfil separado do Chrome ou Edge. Você escolhe o que os agentes de um grupo
  [podem ver e fazer em outro](docs/reference.md#groups-that-do-not-reach-each-other).
- **Modelos.** Escolha o modelo padrão de cada CLI, na lista que o próprio CLI dá, e outro para um agente específico.
- **Cabe no celular.** A janela se adapta a uma tela pequena, para quando você acessa o computador de longe.
- **Tudo pela linha de comando.** O que a janela faz, o `atray` também faz.

## Instalar

**Windows 10 e 11.** Você precisa do [Windows Terminal](https://aka.ms/terminal) e do
[.NET 10 Runtime](https://dotnet.microsoft.com/download/dotnet/10.0). Baixe o zip em
[Releases](https://github.com/victortassinari/agent-tray/releases), extraia e, nessa pasta, rode:

```powershell
powershell -ExecutionPolicy Bypass -File scripts\install.ps1
```

**macOS 12 ou mais novo, e Linux.** No macOS não precisa de mais nada; no Linux, o `tmux` e o ICU são instalados junto, se faltarem.

```bash
curl -fsSL https://raw.githubusercontent.com/victortassinari/agent-tray/main/scripts/install.sh | bash
```

Instala só para o seu usuário e inicia com o computador. Os programas não são assinados por um desenvolvedor registrado. No macOS, na primeira vez,
permita que o Agent Tray controle o Terminal: é assim que ele abre, esconde e mostra as janelas.

## Usar

| Você quer | Na janela | No terminal |
| --- | --- | --- |
| ver tudo | clique no ícone | `atray list` |
| abrir um terminal | Adicionar, Novo terminal | `atray open ~/code/loja --name Loja --group Trabalho` |
| esconder e trazer de volta | o botão no cartão | `atray hide <id>`, `atray show <id>`, `atray hide --all` |
| retomar uma conversa antiga | Adicionar, Retomar uma conversa antiga | `atray recent` |
| criar um agente e o grupo dele no WhatsApp | Adicionar, Novo agente | `atray new-agent Casa --new-group "Casa"` |
| escolher quem responde uma conversa | Conversas | `atray route <conta> <conversa> <agente>` |
| ver no navegador | No navegador | `atray web` |
| controlar um servidor sem tela | Computadores | `atray connect <nome no SSH>` |
| escolher o modelo padrão de um CLI | Configurações | `atray settings model <cli> <modelo>` |

`atray help <comando>` explica um deles, com exemplos e como não desperdiçar tokens. `atray skill install` ensina o mesmo aos CLIs do seu computador: põe uma [skill](skill/SKILL.md) onde Claude Code, Codex,
opencode, Grok, Qwen Code e Antigravity procuram, e cada versão nova a mantém em dia, se você não a mudou.

`atray help` mostra o resto. A documentação completa está em inglês: [painel web e servidores](docs/web-panel.md), [agentes](docs/creating-agents.md), [um agente que comanda outros](docs/orchestrating.md), [WhatsApp e Telegram](docs/whatsapp.md) e
[como funciona em cada sistema](docs/reference.md).

[MIT](LICENSE). O Agent Tray não é afiliado aos fabricantes dos agentes que abre.
