# Tela Dividida

Divide uma TV grande (ex.: 4096×2160) em 2 ou 3 "monitores" lado a lado, sem hardware extra.
Uma parte da TV continua sendo a saída real da placa de vídeo; as outras partes são **monitores virtuais**
cuja imagem é capturada e desenhada por cima da TV, no lugar exato onde aparecem.

Para o Windows são monitores separados: janelas maximizam em cada parte, cada uma tem seu zoom,
e o mouse atravessa de uma parte para outra como se fosse uma tela só.

```
┌──────────────────────────────┬────────────┐
│                              │  faixa 1   │
│          principal           │  (real)    │
│          (virtual)           ├────────────┤
│                              │  faixa 2   │
│                              │ (virtual)  │
└──────────────────────────────┴────────────┘
              uma TV só, 3 monitores
```

## Recursos

- **2 ou 3 telas**: principal + faixa, ou principal + faixa dividida em duas.
- **Faixa à direita, à esquerda ou embaixo**, com o principal ocupando de 50% a 90% da TV.
- **Escolha qual parte é a real**: a parte real é a saída direta da placa de vídeo. Vídeos com proteção
  (Netflix e afins) e jogos com a menor latência devem ficar nela.
- **Zoom (escala) por tela**, igual a Configurações > Tela > Escala, direto no painel.
- **Mouse contínuo**: o cursor anda pela imagem que você vê na TV, não pela disposição de monitores do Windows.
- **Encaixe de janelas**: janelas e tela cheia (inclusive navegador em F11) que caem na TV são puxadas
  para a parte real, para não ficarem escondidas atrás das partes virtuais.
- **Avisos de administrador visíveis**: opção para o pedido de administrador do Windows (UAC) aparecer na TV
  mesmo quando o monitor principal é virtual (ver [Avisos de administrador](#avisos-de-administrador-uac)).
- **Volta segura ao normal**: atalho global, item na bandeja, botão de emergência e um processo vigia que
  restaura a TV se o app morrer.
- **Liga sozinho com o Windows** (opcional).

## Requisitos

| Item | Para quê |
|---|---|
| Windows 11 (build 22000 ou mais nova) | Windows.Graphics.Capture sem a borda amarela |
| [Virtual Display Driver](https://github.com/VirtualDrivers/Virtual-Display-Driver) (`winget install VirtualDrivers.Virtual-Display-Driver`) | Monitor virtual da maior parte virtual |
| [Parsec Virtual Display Driver](https://github.com/nomi-san/parsec-vdd) | Segundo monitor virtual, só no modo de 3 telas |
| Placa de vídeo com DirectX 11 | Captura e desenho das partes virtuais |
| .NET 8 SDK | Só para compilar |

O Virtual Display Driver fica lento (≈3 fps) quando cria dois monitores, por isso a segunda parte virtual
usa o driver da Parsec.

## Instalação

1. Instale o Virtual Display Driver:
   ```powershell
   winget install VirtualDrivers.Virtual-Display-Driver
   ```
2. Rode como administrador o script que registra o driver e cria a configuração inicial:
   ```powershell
   powershell -ExecutionPolicy Bypass -File setup\instalar-driver.ps1
   ```
3. (Só para 3 telas) instale o Parsec Virtual Display Driver.
4. Compile e publique na pasta `app`:
   ```powershell
   dotnet publish -c Release -r win-x64 --self-contained true -o app
   ```
5. Abra o painel: `app\TelaDividida.exe --painel`. Vale criar um atalho na área de trabalho para isso.

Na primeira vez que você ligar uma divisão nova, o app pede permissão de administrador para cadastrar
as resoluções no driver.

## Uso

### Painel

`TelaDividida.exe --painel` abre o painel de controle (também pela bandeja: duplo clique no ícone).

- **Onde fica a faixa**: esquerda, direita ou embaixo.
- **Faixa dividida**: divide a faixa em duas partes (3 telas) e escolhe o tamanho de cada uma.
- **Monitor real**: qual parte é a saída direta da TV.
- **Tamanho do principal**: régua de 50% a 90% e atalhos 60/65/70/75/80.
- **Ligar / Desligar / Reiniciar** a divisão.
- **Zoom de cada tela**: 100% a 200%.
- **Opções**: ligar com o Windows, encaixar janelas, avisos de administrador visíveis na TV.
- **Atalhos**: configurações de tela do Windows, pasta de configuração e log, e o botão de emergência.

### Desligar

- **Ctrl+Alt+Shift+F12** em qualquer lugar.
- Ícone da bandeja > "Desligar e voltar à tela normal".
- Painel > Desligar, ou "Emergência: TV de volta ao normal".
- `TelaDividida.exe --stop` ou `TelaDividida.exe --restore`.

### Linha de comando

| Comando | O que faz |
|---|---|
| `TelaDividida.exe` | Liga a divisão com a configuração salva |
| `--painel` | Abre o painel (uma instância só) |
| `--stop` | Pede para a instância em execução desligar e espera |
| `--restore` | Volta a TV ao normal (TV sozinha e principal, monitores virtuais desligados) |
| `--list` | Escreve no log os monitores e modos atuais |
| `--parsec-test [ms]` | Cria e remove um monitor da Parsec, registrando o resultado no log |
| `--driver N WxH,... [WxH]` | (admin, uso interno) grava as resoluções no driver e reinicia os monitores virtuais |
| `--uac 0\|1` | (admin, uso interno) grava `PromptOnSecureDesktop` |
| `--watchdog PID` | (uso interno) restaura a TV se o processo PID morrer sem sair direito |

## Configuração

Fica em `%LOCALAPPDATA%\TelaDividida\config.txt` (prefira mudar pelo painel):

| Chave | Valores | Padrão |
|---|---|---|
| `divisao` | 50–90, porcentagem do principal | 70 |
| `posicao` | `direita`, `esquerda`, `baixo` | `direita` |
| `real` | `principal`, `faixa1`, `faixa2` (`faixa` = faixa inteira) | `faixa` |
| `faixa_dividida` | `1` = 3 telas | `0` |
| `faixa_divisao` | 10–90, tamanho da primeira parte da faixa | 30 |
| `encaixe` | `1` = encaixar janelas na parte real | `1` |
| `driver` | resoluções já cadastradas no driver (gerado pelo app) | |

Na mesma pasta: `log.txt` (log detalhado), `estado.txt` (qual monitor mostra cada parte enquanto está ligado)
e `state.txt` (configuração da barra de tarefas a restaurar).

## Como funciona

1. **Plano** (`Layout.MakePlan`): calcula os retângulos de cada parte na TV, arredondados para múltiplos de 8.
2. **Monitores** (`Layout.Apply`): liga os monitores virtuais com o tamanho exato de cada parte virtual e os
   posiciona encostados na borda da TV mais próxima de onde cada parte é desenhada. O monitor da parte
   principal vira o monitor principal do Windows (é onde fica a barra de tarefas).
3. **Sobreposição** (`Overlay.cs`): para cada parte virtual, uma janela sem borda, sempre no topo e que não rouba
   foco cobre a área da TV correspondente. Ela captura o monitor virtual com Windows.Graphics.Capture e copia
   cada quadro 1:1 para um swap chain Direct3D 11 (custo ≈0,1 ms por quadro).
4. **AppBar**: essas janelas se registram como barras de aplicativo, então a área de trabalho da TV vira só a
   parte real e janelas maximizadas nela não ficam escondidas.
5. **Mouse** (`MouseBridge.cs`): um hook de mouse de baixo nível converte cada movimento para o espaço da imagem
   da TV, acha a parte sob o novo ponto e coloca o cursor no monitor correspondente.
6. **Encaixe** (`WindowFitter.cs`): eventos de janela puxam para a parte real as janelas e telas cheias que caem
   na TV.
7. **Driver** (`DriverSetup.cs`): o Virtual Display Driver só aguenta ≈42 resoluções. Com a faixa inteira, ele
   guarda todos os tamanhos da família atual (o deslizador não pede admin). Com a faixa dividida, ele guarda os
   tamanhos exatos, e mudar os tamanhos pede admin.
8. **Parsec** (`ParsecVdd.cs`): o monitor da Parsec é criado por IOCTL e só vive enquanto o app manda sinal a
   cada 100 ms, então um travamento nunca deixa monitor fantasma.
9. **Saída segura**: ao sair (ou se o app cair) a TV volta a ser a única tela e a principal, e a barra de tarefas
   volta como estava.

### Arquivos

| Arquivo | Conteúdo |
|---|---|
| `Program.cs` | Entrada, modos de linha de comando, ciclo de vida, bandeja, atalho, vigia |
| `Layout.cs` | Plano da divisão, montagem e restauração dos monitores |
| `Overlay.cs` | Janela de captura e desenho de cada parte virtual |
| `MouseBridge.cs` | Cursor contínuo entre as partes |
| `WindowFitter.cs` | Encaixe de janelas na parte real |
| `Panel.cs` | Painel de controle |
| `Config.cs` | Leitura e gravação da configuração |
| `DriverSetup.cs` | Resoluções do Virtual Display Driver (parte com admin) |
| `ParsecVdd.cs` | Controle do Parsec Virtual Display Driver |
| `UacPrompt.cs` | Opção de avisos de administrador visíveis |
| `Dpi.cs` | Zoom por monitor |
| `Native.cs` | Declarações Win32 |
| `setup/` | Instalação do driver, ícone e scripts de teste (layout, mouse, resoluções, tela cheia) |

## Avisos de administrador (UAC)

Por padrão o Windows mostra o pedido de administrador numa **área de trabalho segura** (a tela fica escura),
sempre no **monitor principal**. Quando o principal é uma parte virtual, essa tela não pode ser capturada:
a TV fica escura e o botão de aceitar não aparece.

A opção **"Avisos de administrador visíveis na TV"** no painel muda a política
`HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System\PromptOnSecureDesktop` para `0`. O pedido passa a
aparecer como uma janela comum, sem escurecer a tela, e o app consegue mostrá-lo.

Contra: sem a área de trabalho segura, o Windows considera o pedido um pouco menos protegido contra programas
tentando clicar nele (programas sem privilégio continuam bloqueados). Desmarcar a opção volta ao padrão.

Sem a opção, a alternativa é desligar a divisão antes de aceitar o aviso, ou deixar o principal como parte real.

## Limitações conhecidas

- O arquivo de configuração do Virtual Display Driver é gerado com `NVIDIA GeForce RTX 4070` como placa de
  vídeo; ajuste `DriverSetup.cs` (e os scripts em `setup/`) para outra GPU.
- A TV é detectada como o primeiro monitor real conectado à placa NVIDIA, ou o primeiro monitor real se não houver.
- Vídeos com proteção de cópia (DRM) ficam pretos nas partes virtuais: use a parte real para eles.
- A captura das partes virtuais roda a até 60 fps.

## Licença

[MIT](LICENSE). Os drivers de monitor virtual (Virtual Display Driver e Parsec Virtual Display Driver) são
projetos separados, com licenças próprias, e não fazem parte deste repositório.
