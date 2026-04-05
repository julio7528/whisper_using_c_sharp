# Hybrid Loopback Whisper

Aplicativo C# para:

- capturar o áudio do dispositivo de saída padrão do Windows via WASAPI loopback
- converter para mono `16 kHz`
- chamar um executável local do `whisper.cpp`

## Build

```powershell
powershell -ExecutionPolicy Bypass -File .\csharp\build.ps1
```

## Execução

Execute em uma única linha (não use quebras de linha com `` ` ``):

```powershell
C:\dev\whisper\csharp\bin\HybridLoopbackWhisper.exe --whisper-exe C:\dev\whisper\whisper.cpp\build-cuda126\bin\Release\whisper-cli.exe --model C:\dev\whisper\whisper.cpp\models\ggml-base.bin --language pt --segment-seconds 3
```

Ou via variáveis de ambiente:

```powershell
$env:WHISPER_CPP_EXE="C:\dev\whisper\whisper.cpp\build-cuda126\bin\Release\whisper-cli.exe"
$env:WHISPER_MODEL="C:\dev\whisper\whisper.cpp\models\ggml-base.bin"
C:\dev\whisper\csharp\bin\HybridLoopbackWhisper.exe --language pt --segment-seconds 3
```

### Caminhos neste repositório

| Recurso | Caminho |
|---|---|
| Executável (CUDA 12.6) | `whisper.cpp\build-cuda126\bin\Release\whisper-cli.exe` |
| Modelo base | `whisper.cpp\models\ggml-base.bin` |

> **CUDA / GPU:** O `whisper-cli.exe` da pasta `build-cuda126` detecta automaticamente a GPU (testado em GTX 1050 Ti — VRAM 4 GB, compute capability 6.1).

## Parâmetros

| Parâmetro | Descrição | Padrão |
|---|---|---|
| `--whisper-exe` | Caminho para o `whisper-cli.exe` | `WHISPER_CPP_EXE` |
| `--model` | Caminho para o arquivo `.bin` do modelo | `WHISPER_MODEL` |
| `--language` | Idioma (ex: `pt`, `en`) | `WHISPER_LANGUAGE` |
| `--segment-seconds` | Duração de cada segmento de áudio | `3` |
| `--target-rate` | Taxa de amostragem alvo | `16000` |
| `--args-template` | Template de argumentos passados ao whisper | ver abaixo |
| `--keep-temp` | Não apaga arquivos temporários de áudio | — |

## Variáveis de ambiente aceitas

- `WHISPER_CPP_EXE`
- `WHISPER_MODEL`
- `WHISPER_LANGUAGE`
- `WHISPER_SEGMENT_SECONDS`
- `WHISPER_TARGET_RATE`
- `WHISPER_ARGS_TEMPLATE`

## Observações

- O binário do `whisper.cpp` e o modelo precisam existir localmente.
- O template padrão de argumentos é:

```text
-m "{model}" -f "{input}" -l {language} -mc 256 -sow -np -nt
```

- Se a sua build do `whisper.cpp` usar outros parâmetros, ajuste com `--args-template`.



# Example of process running (youtube portuguese video playing)

PS C:\dev\whisper> C:\dev\whisper\csharp\bin\HybridLoopbackWhisper.exe --whisper-exe C:\dev\whisper\whisper.cpp\build-cuda126\bin\Release\whisper-cli.exe --model C:\dev\whisper\whisper.cpp\models\ggml-base.bin --language pt --segment-seconds 3         
Capturando loopback do dispositivo padrão do Windows
Endpoint ID: {0.0.0.00000000}.{b612c4e7-c9fa-4023-8627-7cca153f3d93}
Formato mix: 2 canais, 48000 Hz, 32 bits, float
Janela de transcrição: 3s
Target para whisper.cpp: mono 16000 Hz

Pressione Ctrl+C para parar.

[19:17:48] o grove lake
[19:17:51] M Chris, aqui e a cada um dos membros desse canal.
[19:17:54] membro que tem acesso a conteúdos exclusivos,
[19:17:57] apas mentais, acessar vidros antecipados, acessar o nosso servidor.
[19:18:00] do ano de escorde, acessos nossos minicurso de sobrevivência no Brasil.
[19:18:03] São três planas diferentes, você consegue ver os valores.
[19:18:06] os benefícios aqui do lado, fiquem à vontade para se tornar um membro.
[19:18:09] caso você queira e caso você possa por favor não comprometer
[19:18:12] está suarrendo e também não se individe por causa de mim. Tá certo?
[19:18:15] você também consegue me ajudar gratuitamente. Comenta.
[19:18:29] tentando compartilhando e engajando com os vídeos.
