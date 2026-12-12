# MeuFPS — instruções de projeto

## Contexto e escopo

Leia `README.md`, estas instruções e o estado do repositório antes de trabalhar. O MeuFPS é um aplicativo Windows em C#/.NET 8 com WPF. Preserve o modo real, o modo de simulação, os backups e os logs. Não prometa ganho de FPS sem medição repetível.

## Skills locais

- Use `meufps-context-efficient` em tarefas de implementação, correção, investigação ou manutenção para reduzir leitura de contexto sem pular verificações relevantes.
- Use `meufps-wpf-layout` quando uma alteração tocar XAML, estilos, recursos visuais, diálogos ou layout.
- As instruções das skills ficam em `.agents/skills/`. Se o cliente atual não as listar automaticamente, leia o respectivo `SKILL.md` pelo caminho antes de executar a tarefa.

## Desenvolvimento não intrusivo

Considere que o usuário pode estar jogando em tela cheia durante o desenvolvimento.

- Não abra janelas que possam roubar o foco do jogo. Não inicie o MeuFPS automaticamente após compilações nem abra navegadores, terminais visíveis ou ferramentas gráficas que possam interromper a sessão.
- Não minimize, redimensione ou interfira na janela ativa. Não simule cliques, movimentos do mouse ou comandos de teclado na sessão do usuário.
- Execute compilações, testes automatizados e análises em segundo plano, sem interface gráfica. Limite o trabalho às verificações necessárias e evite processos que consumam CPU, GPU, memória ou disco excessivamente.
- Não altere configurações do Windows durante o desenvolvimento.
- Se uma validação visual for indispensável, solicite autorização explícita antes de executá-la. Enquanto aguarda, prossiga com o trabalho em segundo plano e registre na entrega os cenários visuais pendentes para uma sessão autorizada fora do jogo.

## Executável oficial

- Mantenha uma única versão executável oficial em `L:\MeuFPS\bin\IconCenteredV3\MeuFPS.exe`. Incorpore todas as melhorias à versão principal e confirme que o atalho habitual na Área de Trabalho aponta para essa build atualizada.
- Use arquivos e diretórios temporários somente quando forem estritamente necessários para testes. Remova-os assim que terminar a validação. Evite diretórios permanentes com builds alternativas, cópias do aplicativo ou outros arquivos gerados redundantes.
- Se o executável oficial estiver em uso, solicite autorização explícita antes de fechar o MeuFPS para substituí-lo. Não contorne o bloqueio com outra versão permanente, não encerre o jogo e não interfira na sessão em tela cheia.
- Antes de remover saídas redundantes, valide a versão oficial e confirme que os destinos contêm apenas arquivos de desenvolvimento descartáveis. Preserve código-fonte, recursos, configurações, perfis, logs e backups do usuário.

## Responsividade e interface WPF

- Preserve a identidade visual e reutilize recursos compartilhados de `App.xaml`, `Resources/` e `Components/`.
- Prefira `Grid`, `DockPanel`, `StackPanel`, tamanhos mínimos coerentes e rolagem para conteúdo que possa exceder a janela. Não fixe dimensões em áreas que precisam encolher.
- Mantenha conteúdo legível, controles alcançáveis e navegação por teclado em janela estreita, maximizada e em escalas de 100%, 125% e 150%.
- Preserve contraste, foco visível, estados selecionado, desabilitado e de erro. Evite elementos decorativos sem função e textos que repitam rótulos.
- Operações demoradas devem seguir os padrões assíncronos já usados pela aplicação, sem bloquear a interface.

## Distribuição comercial

- Verifique e registre origem, licença, compatibilidade com uso comercial e obrigações de redistribuição de dependências e recursos de terceiros, incluindo fontes, ícones, imagens e código. Se os termos forem incertos, sinalize o item para revisão antes de incorporá-lo ou distribuí-lo.
- Use nomes de terceiros apenas para identificar produtos ou orientar o usuário, sem sugerir parceria, certificação ou endosso. Evite alegações de ganhos de FPS ou compatibilidade sem verificação.
- Registre decisões pendentes sobre licenças, marcas, privacidade e alegações de desempenho para revisão antes de uma publicação comercial. O registro não inclui redigir termos de uso, declarar conformidade jurídica ou publicar o aplicativo.

## Validação

Revise o diff antes da entrega. Execute apenas as verificações proporcionais à alteração. Para mudanças de XAML ou estilos, confira o resultado renderizado somente com autorização explícita e registre limitações reais de validação.

Validação visual pendente da última revisão de layout: conferir as escalas de 125% e 150% em janela estreita e maximizada, incluindo legibilidade, foco visível e ausência de rolagem horizontal.
