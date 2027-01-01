# Conferência do USB com outros projetos

O Controle PTZ move a câmera pelos controles UVC do driver de vídeo do Windows. Em 31 de dezembro de 2026, esse trecho foi comparado com oito projetos públicos que já fazem o mesmo. O código daqui foi escrito do zero, sem copiar trechos deles.

A comparação não substitui o teste na câmera. Na HCSTVCON HC-HK10UH, para a qual o programa foi feito, o zoom funcionou por USB com o OBS aberto e as setas da versão 1.0.0 não moveram a câmera. Desde a 1.0.1 o programa anda por posição quando o comando de girar é aceito e a câmera não sai do lugar. Com isso as setas para os lados funcionaram nela e as setas para cima e para baixo quase não andavam. Por posição, a velocidade era medida pelo curso de cada eixo, e o vertical é mais curto. A 1.1.1 usa a mesma velocidade nos dois. Falta confirmar o vertical nela.

## O que o vídeo da HC-HK10UH mostrou

Em 31 de dezembro de 2026, com a 1.1.3, a tela do OBS foi filmada a 24 quadros por segundo enquanto alguém apertava as setas. O deslocamento da imagem foi medido quadro a quadro, descontando o balanço do celular. Os graus são estimados pela proporção entre os toques.

| O que foi feito | O que a câmera fez |
|---|---|
| Toque curto | Um movimento de uns 3 graus em 0,2 segundo, com arranque e freada |
| Seta segurada na velocidade normal | Lances de uns 6 graus a cada 0,28 segundo. Entre um e outro ela quase para |

O programa mandava uma posição nova a cada 60 ms. A câmera só começa a seguinte quando termina a atual, e as ordens que chegam no meio se juntam em um passo maior. Os tempos batem com uma aceleração constante: um grau leva perto de 114 ms, e o tempo cresce com a raiz da distância.

Por isso, na 1.2.0:

- Com a tecla segurada por mais de 0,7 segundo, o programa experimenta um comando de girar por vez. Só fica com ele se a câmera passar do último destino pedido e depois parar quando mandam. O mesmo vale para o zoom.
- Se ela girar e ignorar a parada, a parada vai por todos os comandos conhecidos até a posição sossegar, e aquele comando é descartado. Na 1.2.0 isso falhava quando a câmera também ignorava as ordens de posição, e ela ia até o fim do curso. A 1.2.1 corrige.
- Se nenhum servir, as setas andam em passos curtos, e cada ordem espera a anterior acabar. Em uma câmera simulada com esses tempos, o balanço em volta de um giro uniforme caiu de 1 grau para menos de 0,35 na velocidade normal. Ela também fica mais lenta: de uns 21 para uns 12 graus por segundo.

## Ponto a ponto

| Ponto | Nos outros projetos | No Controle PTZ |
|---|---|---|
| Abrir os controles sem abrir o vídeo | [uvc-ptz-win][abrir-1] pede `IUnknown`. [e1miran/PTZControl][abrir-2] pede `IBaseFilter`, que a Logitech PTZ Pro 2 [recusa][hardware] | Tenta os dois, nessa ordem |
| Ignorar câmeras virtuais | [ptz-controller][virtual] descarta as que não têm caminho de dispositivo | Lista só as que têm fabricante e modelo USB no caminho |
| Girar por velocidade | Controles 10 e 11, cada projeto com suas bandeiras: 0x12, 0x10 e 0 no [ptz-camera-controller][girar-1], 0x2 e 0x10 no [LogiGroupPTZ][girar-2], 0 no [xMRi/PTZControl][girar-3], 0x2 no [obs-ptz][girar-4] | Tenta 0x12, 0x10 e 0, depois o caminho direto, e guarda o que a câmera aceitar |
| Caminho direto do driver | [ptz-controller][direto] usa `IKsPropertySet` com um pedido de 40 bytes | Igual, só quando o caminho comum é recusado |
| Parar | Os cinco que giram por velocidade mandam 0 quando a tecla é solta. Na PTZ Pro 2, a bandeira 0x2 move a câmera e [ignora a parada][hardware] | 0x2 fica por último. A parada é repetida depois de 200 ms. Se a posição ainda mudar, a parada vai de todos os jeitos conhecidos |
| Diagonal | Na PTZ Pro 2, parar um eixo [freia o outro][hardware] | Ao parar um eixo, manda de novo o comando do outro |
| Girar sem sair do lugar | Nenhum confere | Se a posição não muda com o comando de girar, as setas passam a mandar a posição, um passo de cada vez, e o programa experimenta os outros comandos, começando pelo que leva pan e tilt juntos (controle 17). O que funcionar fica guardado para aquele modelo de câmera |
| Ir a uma posição | Posição absoluta com a bandeira 0x2 ([uvc-ptz-win][posicao-1], [obs-ptz][posicao-2]) | Igual, e confere onde a câmera chegou |
| Foco | 0x1 para automático e 0x2 para manual ([ptz-camera-controller][foco-1], [obs-ptz][foco-2]) | Igual, mantendo a distância atual |
| Ritmo dos comandos | O [obs-ptz][ritmo] manda um a cada 60 ms, porque uma câmera às vezes parava de responder com 33 por segundo | Um a cada 60 ms. Por posição, cada passo espera o anterior acabar |
| Câmera que não informa a posição | A PTZ Pro 2 anda, mas [não diz onde está][hardware] | As setas funcionam e as cenas ficam com cadeado |
| Câmera de cabeça para baixo | [ptz-camera-controller][lados-1] e [PtzCamControl][lados-2] têm opção de inverter cada eixo | Botões ⇄ e ⇅ na página da câmera |
| Cabo solto | O [obs-ptz][cabo] percebe e procura a câmera de novo | Confere a cada 2 segundos e reconecta. Se a câmera ficou girando, a primeira ordem é parar |

## O que mudou aqui por causa da comparação

- Faltava trocar os lados para a câmera presa de cabeça para baixo.
- As cenas ficavam acesas em uma câmera que anda mas não informa a posição.
- Uma câmera que não respondia a nenhuma leitura de posição caía e voltava a cada 6 segundos, porque o silêncio era tomado como cabo solto. O defeito apareceu com uma webcam de verdade.
- Uma câmera que ficasse girando quando o cabo soltava continuava girando depois de reconectar. Na rede acontecia o mesmo quando a ordem de parar se perdia.

## Com o OBS aberto

O [uvc-ptz-win][obs-1] avisa que o controle costuma funcionar com outro programa usando o vídeo, e o [ptz-controller][obs-2] foi feito para uso junto com o OBS. A biblioteca [duvc-ctl](https://allanhanan.github.io/duvc-ctl/sphinx/api/cpp/sections/11_device-support-compatibility.html) cita câmeras que ignoram comandos durante a transmissão. Por isso o teste da câmera deve ser repetido com o OBS aberto.

## Projetos comparados

| Projeto | Câmera citada | Licença |
|---|---|---|
| [extolhim8/ptz-camera-controller](https://github.com/extolhim8/ptz-camera-controller) | Logitech PTZ Pro 2 | MIT |
| [PramaAditya/ptz-controller](https://github.com/PramaAditya/ptz-controller) | Logitech GROUP | MIT |
| [a5768549/uvc-ptz-win](https://github.com/a5768549/uvc-ptz-win) | Hikvision USB | MIT |
| [glikely/obs-ptz](https://github.com/glikely/obs-ptz) | Várias, como plugin do OBS | GPL-2.0 |
| [xMRi/PTZControl](https://github.com/xMRi/PTZControl) | Logitech PTZ Pro 2 e Rally | GPL-3.0 |
| [e1miran/PTZControl](https://github.com/e1miran/PTZControl) | Não cita | AGPL-3.0 |
| [NTMPowers/LogiGroupPTZ](https://github.com/NTMPowers/LogiGroupPTZ) | Logitech GROUP | Sem licença declarada |
| [israfeelmasum/PtzCamControl](https://github.com/israfeelmasum/PtzCamControl) | EMEET | Sem licença declarada |

[hardware]: https://github.com/extolhim8/ptz-camera-controller/blob/2342d8f3c3e46ee2a7c76587e88e1a516dd5a584/docs/HARDWARE.md
[abrir-1]: https://github.com/a5768549/uvc-ptz-win/blob/2519b9920a02cc1e8d844693deef7eeaa33e6fcd/uvc-ptz.ps1#L156-L164
[abrir-2]: https://github.com/e1miran/PTZControl/blob/9dde6551590eab44ec1a15832b6ff7fa72590f1d/source/PTZControl.cs#L556-L563
[virtual]: https://github.com/PramaAditya/ptz-controller/blob/49a2455274cc45eda52844fbe3214b2563675dfb/src/camera/directshow.rs#L396-L406
[girar-1]: https://github.com/extolhim8/ptz-camera-controller/blob/2342d8f3c3e46ee2a7c76587e88e1a516dd5a584/src/ptzcontrol/camera/uvc_windows.py#L720-L731
[girar-2]: https://github.com/NTMPowers/LogiGroupPTZ/blob/c1c294164d4caa6e31ce2ee08759ede89104a0c4/Native/DirectShowCamera.cs#L215-L256
[girar-3]: https://github.com/xMRi/PTZControl/blob/cf19dd033bd29ea09e7469752e023e890531226c/PTZControl/ExtensionUnit.cpp#L465-L518
[girar-4]: https://github.com/glikely/obs-ptz/blob/862824e155b3b0e5e281a478fd3c806287c1299b/src/drivers/usb/ptz-usb-backend-windows.cpp#L261-L275
[direto]: https://github.com/PramaAditya/ptz-controller/blob/49a2455274cc45eda52844fbe3214b2563675dfb/src/camera/ks_types.rs#L12-L52
[posicao-1]: https://github.com/a5768549/uvc-ptz-win/blob/2519b9920a02cc1e8d844693deef7eeaa33e6fcd/uvc-ptz.ps1#L282-L292
[posicao-2]: https://github.com/glikely/obs-ptz/blob/862824e155b3b0e5e281a478fd3c806287c1299b/src/drivers/usb/ptz-usb-backend-windows.cpp#L239-L260
[foco-1]: https://github.com/extolhim8/ptz-camera-controller/blob/2342d8f3c3e46ee2a7c76587e88e1a516dd5a584/src/ptzcontrol/camera/uvc_windows.py#L978-L984
[foco-2]: https://github.com/glikely/obs-ptz/blob/862824e155b3b0e5e281a478fd3c806287c1299b/src/drivers/usb/ptz-usb-backend-windows.cpp#L288-L297
[ritmo]: https://github.com/glikely/obs-ptz/blob/862824e155b3b0e5e281a478fd3c806287c1299b/src/drivers/usb/ptz-usb-worker.cpp#L11-L17
[lados-1]: https://github.com/extolhim8/ptz-camera-controller/blob/2342d8f3c3e46ee2a7c76587e88e1a516dd5a584/src/ptzcontrol/ui/settings_dialog.py#L77-L84
[lados-2]: https://github.com/israfeelmasum/PtzCamControl/blob/c5a52cefaa80134c9b67d27471f8890c1a153f05/MainForm.cs#L20-L21
[cabo]: https://github.com/glikely/obs-ptz/blob/862824e155b3b0e5e281a478fd3c806287c1299b/src/drivers/usb/ptz-usb-backend-windows.cpp#L99-L124
[obs-1]: https://github.com/a5768549/uvc-ptz-win/blob/2519b9920a02cc1e8d844693deef7eeaa33e6fcd/README.md
[obs-2]: https://github.com/PramaAditya/ptz-controller/blob/49a2455274cc45eda52844fbe3214b2563675dfb/README.md
