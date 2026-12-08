# MeuFPS — instruções de projeto

## Contexto e escopo

Leia `README.md`, estas instruções e o estado do repositório antes de trabalhar. O MeuFPS é um aplicativo Windows em C#/.NET 8 com WPF. Preserve o modo real, o modo de simulação, os backups e os logs. Não prometa ganho de FPS sem medição repetível.

## Skills locais

- Use `meufps-context-efficient` em tarefas de implementação, correção, investigação ou manutenção para reduzir leitura de contexto sem pular verificações relevantes.
- Use `meufps-wpf-layout` quando uma alteração tocar XAML, estilos, recursos visuais, diálogos ou layout.
- As instruções das skills ficam em `.agents/skills/`. Se o cliente atual não as listar automaticamente, leia o respectivo `SKILL.md` pelo caminho antes de executar a tarefa.

## Responsividade e interface WPF

- Preserve a identidade visual e reutilize recursos compartilhados de `App.xaml`, `Resources/` e `Components/`.
- Prefira `Grid`, `DockPanel`, `StackPanel`, tamanhos mínimos coerentes e rolagem para conteúdo que possa exceder a janela. Não fixe dimensões em áreas que precisam encolher.
- Mantenha conteúdo legível, controles alcançáveis e navegação por teclado em janela estreita, maximizada e em escalas de 100%, 125% e 150%.
- Preserve contraste, foco visível, estados selecionado, desabilitado e de erro. Evite elementos decorativos sem função e textos que repitam rótulos.
- Operações demoradas devem seguir os padrões assíncronos já usados pela aplicação, sem bloquear a interface.

## Validação

Revise o diff antes da entrega. Execute apenas as verificações proporcionais à alteração. Para mudanças de XAML ou estilos, confira o resultado renderizado quando o ambiente permitir e registre limitações reais de validação.
