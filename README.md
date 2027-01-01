# Controle PTZ

Programa para Windows 11 que comanda uma câmera PTZ pelo teclado numérico, pelas setas e pelo mouse, no mesmo computador do OBS. Cada número guarda uma cena (direção, zoom e foco). Um toque leva a câmera até ela e, com o OBS ligado, troca também a cena da live.

![Painel do Controle PTZ, com o teclado numérico das cenas, a direção, a velocidade, o zoom e os ajustes de imagem. As fotos das teclas são um palco desenhado para o exemplo](docs/painel.png)

A câmera pode estar ligada por USB (padrão UVC), pela rede ou por cabo serial (protocolo VISCA). O programa usa só os controles da câmera e não abre o vídeo, que fica livre para o OBS.

## O que já foi testado

O teclado, as cenas e o painel foram testados com uma câmera simulada. O USB foi testado com uma webcam comum, que aceita brilho e contraste mas não se move. O VISCA e a ligação com o OBS foram testados com programas que imitam a câmera e o servidor do OBS 33.

O primeiro uso em uma câmera PTZ foi na HCSTVCON HC-HK10UH, por USB, com o OBS transmitindo. O zoom funcionou. Ela aceita o comando de girar e não sai do lugar, então o programa passa a mandar a posição, e assim as setas para os lados funcionaram. Com a seta segurada, o movimento saía em lances: um vídeo da tela mostrou que ela trata cada posição como um movimento completo, com arranque e freada. A 1.2.0 procura um comando que gire sem parar e, se não achar, anda em passos curtos. Isso ainda não foi testado nela.

O botão "Testar…" mexe em cada função e mostra o que a câmera obedeceu.

## Baixar e abrir

Baixe o `ControlePTZ.exe` na [página de versões](https://github.com/BrenoAissa/controle-ptz/releases/latest) e abra com dois cliques. Não há instalação. É preciso ter o Windows 11 de 64 bits. Para atualizar, feche o programa e troque o arquivo pelo novo: as cenas continuam guardadas. A versão aparece ao lado do nome, na barra da janela. Quando sai uma mais nova, o painel avisa ao abrir.

O arquivo não tem assinatura digital, então o Windows pode mostrar o aviso azul do SmartScreen. Clique em "Mais informações" e depois em "Executar assim mesmo". Se o [Controle Inteligente de Aplicativos](https://support.microsoft.com/en-us/topic/what-is-smart-app-control-285ea03d-fa88-4d56-882e-6698afdb7003) estiver ligado, ele pode bloquear o programa sem dar essa opção.

## Teclas

A luz do Num Lock mostra de quem é o teclado. Acesa, o teclado numérico e as setas comandam a câmera, mesmo com outro programa na frente. Apagada, as teclas voltam para os outros programas.

| Tecla | O que faz |
|---|---|
| 0 a 9 | Levam a câmera até a cena e põem na live a cena do OBS escolhida para a tecla |
| / | Gravar. Fica aceso, e o próximo número guarda a posição atual. Se o número já tem uma cena, segure ele até a tecla encher |
| Setas | Movem a câmera enquanto estão seguradas |
| Shift com as setas | Movem bem devagar |
| + e − do teclado numérico, ou a roda do mouse sobre o painel | Zoom |
| Enter do teclado numérico, segurado | Centro, com o zoom aberto |
| Vírgula do teclado numérico | Desfaz a última tecla: a câmera volta para onde estava, e a live também |
| * | Foco automático ou fixo. Só esta tecla e o botão mudam o foco: trocar de cena ou dar zoom não mexe nele |

Combinações com Ctrl, Alt ou a tecla Windows continuam indo para os outros programas.

Gravar por cima e ir ao centro pedem a tecla segurada porque um toque sem querer estragaria a live. Uma gravação pode ser desfeita por 2 minutos, no botão ao lado do visor. Enquanto a câmera vai para uma cena, a tecla dela fica piscando.

## Modo compacto

O último botão do alto encolhe a janela. Ela fica só com as cenas e por cima do OBS, e volta ao tamanho de antes no mesmo botão.

![Janela compacta com as dez cenas, no tema claro e no escuro](docs/compacto.png)

## Primeira vez

1. Ligue a câmera, abra o programa e espere o nome dela aparecer no alto do painel.
2. Clique no nome e em "Testar…". A câmera se mexe sozinha por cerca de um minuto. Vale repetir com o OBS aberto.
3. Enquadre cada lugar, aperte Gravar e depois o número da cena. Pelo USB, a direção é guardada em graus inteiros, então a câmera pode dar um pequeno ajuste nessa hora. O quadro que aparece depois dele é o que vai se repetir.
4. Clique no lápis para trocar os nomes.

Se as setas saírem ao contrário, como em uma câmera presa de cabeça para baixo, clique no nome da câmera e use os botões ⇄ e ⇅.

O programa guarda como cada câmera anda, para a seta responder no primeiro toque. Se um dia o movimento ficar aos trancos, clique no nome da câmera e escolha ela de novo na lista, que ele descobre outra vez.

Há câmera que aceita o comando comum de girar e não sai do lugar. Nela, o teste experimenta os outros comandos e fica com o que fizer a câmera girar, ou dar zoom, sem parar. Sem o teste, o programa experimenta um por vez quando uma seta ou o zoom fica apertado por mais de 0,7 segundo, e a câmera dá uma parada curta a cada tentativa. Por isso vale fazer o teste antes, fora do ar. Se um comando fizer a câmera girar e ela ignorar a parada, o programa manda a parada por todos os comandos que conhece e descarta aquele.

## A live, pelo OBS

Ligado ao OBS, um número leva a câmera e troca a cena da live, sem mostrar o giro para quem assiste.

1. No OBS, abra Ferramentas e "Configurações do servidor WebSocket".
2. Marque "Ativar servidor WebSocket", clique em Aplicar e em "Mostrar informações da conexão".
3. Copie a senha do servidor. No Controle PTZ, clique em OBS, cole a senha e clique em "Conectar".

Deixe a senha ligada no OBS, porque esse servidor atende também os outros computadores da rede. No Controle PTZ ela fica cifrada pelo Windows e só serve para o seu usuário neste computador.

Na mesma tela dá para pedir que o OBS abra junto com o programa. Com mais de uma câmera no OBS, confira em "Câmera no OBS" se a escolhida é a que este programa controla.

![À esquerda, a escolha do que a live mostra durante o giro. À direita, a escolha da cena do OBS de uma tecla](docs/obs.png)

### O que a live mostra durante o giro

* Imagem parada: a live fica no último quadro e volta ao vivo quando a câmera chega. É o que vem escolhido, e não pede nada no OBS.
* Outra cena: fica no ar uma cena do OBS sem esta câmera, como o celular mostrando o palco ou uma imagem da igreja. Ela entra e sai com a transição que vocês usam. Como não parece um travamento, é a melhor opção para quem tem o que mostrar.
* O giro: a câmera aparece andando.

O som continua nas três. Fora do ar, clique em "Experimentar" e olhe no OBS como fica. Se a live voltar antes de a câmera parar, escolha "Mais" em "Ao chegar, esperar".

Se alguém mexer nas setas ou no zoom, a câmera volta a aparecer na hora. Se ela não chegar, a imagem parada dura até 6 segundos, e a outra cena, até 15.

### Uma cena do OBS em cada tecla

Clique no lápis, toque na tecla e escolha em "No OBS, mostrar". O nome da cena aparece no canto da tecla, e fica vermelho quando é o que está na live.

Uma tecla sem posição gravada troca só a live. Serve para a letra da música, um vídeo ou os avisos.

No Modo estúdio, a prévia continua como estava. Se alguém trocar de cena no OBS com a câmera no caminho, vale a escolha dessa pessoa.

### A foto de cada tecla

Cada tecla mostra uma foto do que ela enquadra, tirada do OBS quando a cena é gravada e trocada na primeira vez do dia em que ela é usada. As fotos ficam só neste computador, e a de uma tecla some quando ela é liberada.

## O que funciona em cada conexão

O programa pergunta à câmera o que ela aceita e deixa clicável só isso. O resto aparece apagado, com um cadeado.

| Função | Por USB (UVC) | Por VISCA |
|---|---|---|
| Mover, zoom e foco | Quando a câmera declara | Sim |
| Cenas | Gravadas no computador, quando a câmera informa a posição | Gravadas na memória da câmera |
| Brilho, contraluz e imagem | Quando a câmera declara | Sim |
| Seguir pessoa, menu, recalibrar e dormir | Não existem no padrão UVC | Sim, com os comandos usados em câmeras parecidas |

![A mesma tela por USB, com cadeado em Seguir, Menu, Recalibrar e Dormir, e por VISCA, com tudo aceso](docs/usb-e-visca.png)

## VISCA pela rede

O vídeo pode continuar no USB. Ligue o cabo de rede na câmera, veja o IP no menu dela, clique no nome da câmera no alto do painel, digite o IP e clique em "Conectar".

Com a porta vazia, o programa tenta UDP 1259, TCP 5678, TCP 1259 e UDP 52381 (formato da Sony). As cenas gravadas pelo USB precisam ser gravadas de novo, porque por VISCA elas ficam na memória da câmera.

## Onde ficam os dados

As cenas e as configurações ficam em `%AppData%\ControlePTZ`, junto com as cinco últimas cópias e com a pasta `fotos`. O arquivo `%LocalAppData%\ControlePTZ\registro.txt` anota conexões e erros.

O programa funciona sem internet e sem cadastro. Ao abrir, ele pergunta ao GitHub qual é a última versão publicada, e a pergunta não leva nada sobre a igreja, a câmera ou o OBS.

## Compilar

No Windows, com o SDK do .NET 9:

```powershell
dotnet test testes/ControlePTZ.Testes
dotnet build src/ControlePTZ -c Release
```

O resultado é um arquivo só, `src/ControlePTZ/bin/Release/net48/ControlePTZ.exe`. Ele usa o .NET Framework 4.8 e o WebView2, que já vêm no Windows 11.

## Por dentro

O mesmo `.exe` roda em dois processos. O painel recebe as teclas e o mouse, e o motor fala com a câmera. A cada 100 ms o painel confirma que a tecla continua apertada, e sem confirmação por 500 ms o motor para a câmera. Se o motor travar, o painel liga outro, e a primeira ordem dele é parar a câmera. A parada também vai de novo quando o cabo ou a rede volta depois de cair com a câmera girando.

O painel fala com o OBS pelo servidor WebSocket dele, só neste computador. Para parar a imagem, põe na câmera o filtro "Atraso de vídeo (Async)", que já vem no OBS, e tira em seguida. Quatro vezes por segundo ele renova o filtro, e assim o OBS não acumula quadros na memória. Se o programa travar com a imagem parada, ela volta a andar em 2,5 segundos, atrasada, e se acerta quando ele abre de novo. Se travar com outra cena no ar, a live fica nela até alguém trocar no OBS.

A câmera só parte depois que a transição do OBS acaba, e nenhuma troca é pedida no meio de outra: no Modo estúdio, o OBS ignoraria a segunda e se perderia sobre qual cena está no ar.

O trecho do USB foi comparado com oito projetos que já movem câmeras UVC no Windows: veja a [conferência do USB](docs/conferencia-usb.md).

O `.exe` leva dentro dele as bibliotecas do Microsoft Edge WebView2. A licença delas está em [LICENCAS-DE-TERCEIROS.txt](LICENCAS-DE-TERCEIROS.txt).
