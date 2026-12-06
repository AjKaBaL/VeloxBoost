# VeloxBoost

*[English version](README.md)*

Um otimizador de PC para jogos, leve e sem firulas. Sem notícias, anúncios, login ou telemetria, e nada fica rodando em segundo plano.
O `.exe` tem uns 350 KB e abre na hora.

O app vem em **português**, com opção de **inglês**. Na primeira vez que abre, ele pergunta o idioma (Português já vem marcado), e dá para trocar a qualquer hora pelo botão de idioma no menu lateral.

## Download

Baixe o `.exe` mais recente na página de [Releases](https://github.com/AjKaBaL/VeloxBoost/releases/latest):

- `VeloxBoost.exe` (~60 MB): já vem com tudo e roda em qualquer Windows 10/11 x64, sem instalar nada.
- `VeloxBoost-small.exe` (~0,4 MB): precisa do [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0). Se faltar, o Windows mostra um aviso com o link para baixar.

Não tem instalador: é só abrir o `.exe`.

## Como usar

1. Abra o `VeloxBoost.exe`. Ele pede permissão de administrador, porque mexe no registro e no Windows.
2. Na primeira otimização, ele pergunta se você quer criar um **Ponto de Restauração**. Responda **Sim**.
3. Clique em **OTIMIZAR AGORA** ou ligue os interruptores um por um.
4. Reinicie o PC para todos os ajustes valerem.

## O que cada seção faz

| Seção | Ajustes |
|---|---|
| **Início** | CPU e RAM em tempo real e o botão de 1 clique (aplica os ajustes "recomendado", limpa os temporários, libera a memória em espera e limpa o cache DNS) |
| **Sistema & FPS** | Prioridade de jogos (MMCSS), Game DVR desligado, Modo de Jogo, mouse 1:1, prioridade do primeiro plano (0x26). Placa de vídeo: otimizações para jogos em janela e HAGS. Debloat: telemetria, hibernação, transparência e animações |
| **Energia** | Plano oculto Desempenho Máximo (sem economia de USB e PCIe), lista de planos e aviso quando um programa do fabricante (Armoury Crate, MSI Center…) pode trocar o plano sozinho |
| **Rede (Ping)** | Nagle desligado, sem limite de rede para multimídia, economia de energia da placa de rede (EEE/Green Ethernet) desligada, Windows Update sem enviar para outros PCs, DNS (Automático / Cloudflare / Google), limpar DNS, renovar IP, resetar Winsock e teste de ping |
| **Programas** | Fechar os programas que mais usam memória agora, ligar/desligar o que abre com o Windows (igual ao Gerenciador de Tarefas, com aviso para anti-cheat), serviços do fabricante (ASUS, MSI, Lenovo, HP…) de Automático para Manual e prioridade alta por jogo |
| **Limpeza & Backup** | Analisar/limpar temporários, relatórios de erro, cache de shaders e Prefetch, liberar a memória em espera, ponto de restauração, pasta de backups, **Restaurar padrões do Windows** e histórico de tudo que foi feito |

## Como desfazer

- **Um ajuste:** desligue o interruptor. O valor volta ao que era antes.
- **Tudo:** em Limpeza & Backup, clique em **Restaurar padrões do Windows**.
- **Plano B:** o ponto de restauração do Windows, ou os arquivos `.reg` em `C:\ProgramData\VeloxBoost\Backups`
  (dê dois cliques num deles para reimportar).

Os valores originais ficam guardados em `C:\ProgramData\VeloxBoost\state.json`.

## Limitações

- Nenhum otimizador cria FPS do nada. Esses ajustes reduzem travadinhas e atrasos causados pelo Windows. O FPS máximo continua dependendo da placa de vídeo, do processador e das configurações do jogo.
- O Nagle só afeta jogos que usam TCP. A maioria dos jogos de tiro usa UDP.
- Trocar o DNS não muda o ping dentro da partida.
- O cache de shaders e o Prefetch vêm desmarcados, porque limpar os dois deixa os jogos e programas mais lentos na primeira vez que abrem.

## Para desenvolvedores

```
src\VeloxBoost\             app WPF (.NET 10)
  Services\                 ProcessRunner, Reg, BackupService, OptimizerService, PowerService,
                            NetworkService, CleanerService, VendorServices, SystemServices (CPU, RAM, Standby List),
                            Lang (textos em português e inglês)
  Native\NativeMethods.cs   chamadas da API do Windows
  Models\Models.cs          Tweak e CleanTarget
  Themes\Styles.xaml        tema escuro
  MainWindow.xaml(.cs)      interface
  LanguageWindow.xaml(.cs)  escolha do idioma na primeira vez
tests\SmokeTest\            teste que só lê o sistema (não altera nada)
tests\RoundTrip\            teste de ida e volta: aplica tudo de verdade, desfaz e confere (precisa de admin)
tools\make-icon.ps1         gera o ícone
```

Compilar e gerar o `.exe`:

```powershell
dotnet publish src\VeloxBoost -c Release -p:PublishSingleFile=true -o publish
```

Testes (nenhum deles altera o sistema nem abre janela na tela):

```powershell
dotnet run --project tests\SmokeTest -c Release
```

```powershell
dotnet build src\VeloxBoost -c TestBuild -p:TestBuild=true; $env:VELOX_SNAPSHOT_DIR="$PWD\snap"; Start-Process (Get-ChildItem src\VeloxBoost\bin\TestBuild -Recurse -Filter VeloxBoost.exe)[0].FullName -Wait
```

Teste de ida e volta (ALTERA o PC e depois desfaz; pede administrador):

```powershell
dotnet build tests\RoundTrip -c Release; Start-Process (Get-ChildItem tests\RoundTrip\bin -Recurse -Filter RoundTrip.exe)[0].FullName -ArgumentList "$PWD\roundtrip-relatorio.txt" -Verb RunAs -WindowStyle Hidden -Wait
```

O comando de captura abre o app fora da tela, sem foco e sem ícone na barra de tarefas, salva um PNG de cada página em `snap\` e fecha.

## Créditos

Projeto pessoal de AjKaBaL, compartilhado para ajudar quem teve uma ideia parecida. Licença [MIT](LICENSE).
