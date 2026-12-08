---
name: meufps-wpf-layout
description: Preserve e evolua o layout WPF do MeuFPS com responsividade, legibilidade e consistência visual. Use ao alterar XAML, estilos, recursos ou diálogos.
---

# Layout e design WPF do MeuFPS

Use a interface existente como referência. Reaproveite os recursos de `App.xaml`, `Resources/Typography.xaml`, `Resources/Theme.xaml`, `Resources/Styles/Buttons.xaml` e controles em `Components/` antes de criar estilos locais.

Priorize hierarquia, alinhamento, contraste e estados de foco, seleção, erro e desabilitado. Evite cartões extras, gradientes decorativos, badges sem ação e textos redundantes. Mantenha a tipografia e os ícones consistentes com os tokens existentes.

Use layouts fluidos. Áreas que podem encolher devem ter `MinWidth`/`MinHeight` coerentes e rolagem quando necessária, em vez de largura ou altura rígida. Verifique janelas estreitas e maximizadas, além de escala de 100%, 125% e 150%, quando o ambiente permitir. Garanta que foco e teclado continuem utilizáveis.

Em operações assíncronas, mantenha a UI responsiva e comunique carregamento, falha e conclusão de forma legível. Quando possível, capture ou inspecione a renderização após a alteração. Não altere comportamentos de negócio apenas para acomodar layout.
