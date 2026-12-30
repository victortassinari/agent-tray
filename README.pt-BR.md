# Agent Tray

[English](README.md)

Um ícone ao lado do relógio para todos os seus agentes de código. O Agent Tray deixa à mão os terminais do Claude Code, Codex, opencode, Grok,
Antigravity e Qwen Code, esconde sem parar, traz de volta depois de reiniciar e dá a você uma pasta de agentes pessoais, que só gastam tokens quando
alguém fala com eles.

![Agent Tray com dois agentes e quatro terminais, em grupos](docs/images/window-dark.png)

Funciona no **Windows 10 e 11**. A versão para macOS está nos planos.

## O que faz

- **Acha as suas sessões.** Todo terminal de agente aberto aparece pelo nome, com o estado: trabalhando, pronto ou esperando você.
- **Esconde terminais.** A janela some e a sessão continua. Um clique traz de volta.
- **Sobrevive a um reinício.** Quando o computador reinicia, os terminais que estavam abertos voltam, cada um na sua conversa.
- **Grupos.** Separe as sessões em grupos, como Pessoal ou Trabalho, à mão ou pela pasta. Cada grupo é um submenu do ícone.
- **Agentes.** Cada agente é uma pasta com regras, skills, modelo e permissões próprias. Enquanto espera, não há processo: um pedido o acorda, ele retoma
  a mesma conversa, responde e volta a dormir.
- **WhatsApp.** Com o [whatsapp-agent-courier](https://github.com/victortassinari/whatsapp-agent-courier), um agente responde a uma conversa do
  WhatsApp. Esperar não gasta tokens.
- **Navegador próprio.** Um agente ou um grupo pode ter um perfil separado do Chrome ou do Edge, aberto pelo ícone.
- **Leve.** O que fica ligado é um programa pequeno: cerca de 15 MB de memória privada e 0,3% de um núcleo no computador em que foi medido. A janela é
  outro programa, que só existe enquanto está aberta.

## Instalar

Você precisa do Windows 10 ou 11, do [Windows Terminal](https://aka.ms/terminal), do
[.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0) e de pelo menos um dos agentes.

1. Baixe o zip em [Releases](https://github.com/victortassinari/agent-tray/releases) e extraia.
2. Na pasta extraída, rode:

```powershell
powershell -ExecutionPolicy Bypass -File scripts\install.ps1
```

Instala só para o seu usuário, sem administrador, e liga com o Windows (`-NoStartup` desliga isso). Os programas não são assinados, então o Windows pode
mostrar um aviso. Para remover: `scripts\install.ps1 -Uninstall`. Os seus agentes e configurações ficam.

O uso, os comandos e os detalhes estão no [README em inglês](README.md) e em [docs](docs).
