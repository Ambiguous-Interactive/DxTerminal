namespace WallstopStudios.DxCommandTerminal.UI
{
    using System;
    using System.Collections.Generic;
    using Backend;
    using Helper;
    using UnityEngine.UIElements;

    /*
        The signature card owns the command-signature line for both console
        surfaces. Routes resolve per keystroke, so the card updates pooled
        elements in place instead of clearing and rebuilding the hierarchy:
        element creation on the typed-edit path is the #390 allocation
        spike, and children that survive an empty line turn every later
        rebuild into text writes and class toggles. The route/stage cache
        lives here so Reset can invalidate it, and the pool grows only
        when a route needs more argument slots than every earlier route.
    */
    internal sealed class TerminalSignatureCard
    {
        private const string ActiveArgumentClass = "completion-argument-active";

        internal bool Populated
        {
            get { return _populated; }
        }

        private readonly VisualElement _root;
        private readonly List<ArgumentGroup> _arguments = new();
        private Label _name;
        private Label _description;

        /*
            What the labels currently draw. A Reset-and-retype of the same
            command keeps this reference, so its text writes stay skipped.
         */
        private CommandBuilder.SubcommandRoute _renderedRoute;
        private CommandBuilder.SubcommandRoute _cachedRoute;
        private int _cachedStage = -1;
        private bool _populated;

        internal TerminalSignatureCard(VisualElement root)
        {
            _root = root;
        }

        private static Label CreateLabel(string name, string className)
        {
            Label label = new()
            {
                name = name,
                enableRichText = false,
                pickingMode = PickingMode.Ignore,
            };
            label.AddToClassList(className);
#if UNITY_2022_2_OR_NEWER
            label.parseEscapeSequences = false;
#endif
            return label;
        }

        internal void Reset()
        {
            _cachedRoute = null;
            _cachedStage = -1;
            _populated = false;
        }

        internal bool Populate(
            CommandShell shell,
            List<CommandToken> tokens,
            int active,
            int caret,
            out CommandArgument activeArgument,
            out int activeIndex,
            out int totalArguments
        )
        {
            CommandBuilder.SubcommandRoute route = null;
            if (
                shell != null
                && 0 < tokens.Count
                && shell.TryResolveToken(tokens[0], tokens[0].GetVariableName(), out CommandArg nameToken)
                && !string.IsNullOrWhiteSpace(nameToken.contents)
                && shell.TryGetCommand(CommandShell.NormalizeCommandName(nameToken.contents), out CommandInfo command)
            )
            {
                route = command.SyntaxRoute;
            }

            int routed = 1;
            while (route is { IsRouter: true } && routed <= active && routed < tokens.Count)
            {
                CommandToken selector = tokens[routed];
                if (routed == active && caret < selector.End)
                {
                    break;
                }

                if (
                    !shell.TryResolveToken(selector, selector.GetVariableName(), out CommandArg resolved)
                    || !route.Lookup.TryGetValue(resolved.contents ?? string.Empty, out CommandBuilder.SubcommandRoute child)
                )
                {
                    break;
                }

                route = child;
                ++routed;
            }

            CommandArgument[] specs = route?.Specs ?? Array.Empty<CommandArgument>();
            int stage = active - routed;
            if (route?.HasRemaining == true && specs.Length <= stage)
            {
                stage = specs.Length - 1;
            }

            if (ReferenceEquals(_cachedRoute, route) && _cachedStage == stage)
            {
                activeArgument = 0 <= stage && stage < specs.Length ? specs[stage] : null;
                activeIndex = stage;
                totalArguments = specs.Length;
                return false;
            }

            _cachedRoute = route;
            _cachedStage = stage;
            if (route == null)
            {
                _populated = false;
                activeArgument = null;
                activeIndex = -1;
                totalArguments = specs.Length;
                return true;
            }

            _populated = true;
            EnsureArguments(specs.Length);
            int poolCount = _arguments.Count;
            bool hasActiveArgument = 0 <= stage && stage < specs.Length;

            if (!ReferenceEquals(_renderedRoute, route))
            {
                _renderedRoute = route;
                _name.text = LogTextSanitizer.Sanitize(route.FullPath);
                _description.text = LogTextSanitizer.Sanitize(route.Help ?? string.Empty);
            }

            for (int i = 0; i < poolCount; ++i)
            {
                ArgumentGroup argument = _arguments[i];
                bool shown = i < specs.Length;
                if (shown != argument.Shown)
                {
                    argument.Shown = shown;
                    argument.Root.style.display = shown ? StyleKeyword.Null : DisplayStyle.None;
                }

                argument.Root.EnableInClassList(ActiveArgumentClass, shown && i == stage);
                argument.Root.EnableInClassList("completion-argument-inactive", shown && hasActiveArgument && i != stage);
                if (!shown)
                {
                    continue;
                }

                CommandArgument spec = specs[i];
                if (!ReferenceEquals(argument.Spec, spec))
                {
                    argument.Spec = spec;
                    argument.Name.text = spec.IsRequired ? spec.Name + ": " : "[" + spec.Name + ": ";
                    argument.Type.text = LogTextSanitizer.Sanitize(spec.SignatureType);
                    argument.Suffix.EnableInClassList("completion-argument-default", !spec.IsRequired && !spec.IsRemaining);
                    string typeClass = "completion-type-" + (spec.HasChoices ? CommandSyntaxClassifier.CommandSyntaxRole.Choice : spec.SyntaxRole);
                    if (!string.Equals(argument.TypeClass, typeClass, StringComparison.Ordinal))
                    {
                        if (argument.TypeClass != null)
                        {
                            argument.Type.EnableInClassList(argument.TypeClass, false);
                        }

                        argument.Type.EnableInClassList(typeClass, true);
                        argument.TypeClass = typeClass;
                    }
                }

                /*
                    The suffix embeds a default's display text, which a
                    mutable reference default can change between rebuilds;
                    recompute it even when the spec instance is unchanged.
                 */
                argument.Suffix.text = LogTextSanitizer.Sanitize(spec.SignatureSuffix);
            }

            activeArgument = 0 <= stage && stage < specs.Length ? specs[stage] : null;
            activeIndex = 0 <= stage && stage < specs.Length ? stage : -1;
            totalArguments = specs.Length;
            return true;
        }

        private void EnsureArguments(int argumentCount)
        {
            if (_name == null)
            {
                _name = CreateLabel("SignatureCommand", "completion-signature-name");
                _description = CreateLabel("SignatureDescription", "completion-signature-description");
                _root.Add(_name);
                _root.Add(_description);
            }

            while (_arguments.Count < argumentCount)
            {
                ArgumentGroup argument = new ArgumentGroup();
                _arguments.Add(argument);
                _root.Insert(_arguments.Count, argument.Root);
            }
        }

        private sealed class ArgumentGroup
        {
            internal readonly VisualElement Root;
            internal readonly Label Name;
            internal readonly Label Type;
            internal readonly Label Suffix;
            internal CommandArgument Spec;
            internal string TypeClass;
            internal bool Shown;

            internal ArgumentGroup()
            {
                Root = new VisualElement();
                Root.AddToClassList("completion-signature-argument");
                Name = CreateLabel(null, "completion-signature-part");
                Name.AddToClassList("completion-argument-name");
                Type = CreateLabel(null, "completion-signature-part");
                Suffix = CreateLabel(null, "completion-signature-part");
                Root.Add(Name);
                Root.Add(Type);
                Root.Add(Suffix);
            }
        }
    }
}
