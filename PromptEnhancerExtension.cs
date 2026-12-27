using FreneticUtilities.FreneticExtensions;
using Newtonsoft.Json.Linq;
using SwarmUI.Accounts;
using SwarmUI.Backends;
using SwarmUI.Builtin_ComfyUIBackend;
using SwarmUI.Core;
using SwarmUI.Media;
using SwarmUI.Text2Image;
using SwarmUI.Utils;
using SwarmUI.WebAPI;
using System.IO;
using System.Net.WebSockets;
using System.Runtime.CompilerServices;

namespace PromptEnhancer;

/// <summary>Uses the diffusion model's own LLM text encoder (via ComfyUI's 'TextGenerate' node) to expand the prompt before it gets encoded.</summary>
public class PromptEnhancerExtension : Extension
{
    /// <summary>Feature flag, auto-enabled on backends that have the 'TextGenerate' or 'TextGenerateV2' node.</summary>
    public const string Feature = "text_generate";

    /// <summary>Feature flag for backends that have the 'LoadLoraTextEncoder' node, to apply <see cref="Loras"/> without a diffusion model input.</summary>
    public const string LoraTextEncoderFeature = "pe_lora_text_encoder";

    /// <summary>Feature flag for backends that have 'TextGenerateV2', used in place of the deprecated 'TextGenerate' when available.</summary>
    public const string TextGenerateV2Feature = "pe_text_generate_v2";

    /// <summary>Feature flag for backends that have the 'TextDecensor' node, for <see cref="Decensor"/>. Also the ID to install that node with.</summary>
    public const string DecensorFeature = "text_decensor";

    /// <summary>Value of <see cref="PromptUpsampler"/> that means "reuse the encoder the diffusion model already loads".</summary>
    public const string UseModelEncoder = "default";

    public static T2IParamGroup Group;

    public static T2IRegisteredParam<string> PromptUpsampler, Loras, EncoderType, SystemPrompt;

    public static T2IRegisteredParam<int> MaxLength, TopK;

    public static T2IRegisteredParam<double> Decensor, Temperature, TopP, MinP, RepetitionPenalty;

    public static T2IRegisteredParam<bool> PromptImages, Thinking, SubPrompts;

    public static PermInfo PermEditSystemPrompts = Permissions.Register(new("prompt_enhancer_edit_system_prompts", "[Prompt Enhancer] Edit System Prompts", "Allows the user to create, edit and delete their own Prompt Enhancer system prompts.", PermissionDefault.USER, Permissions.GroupUser));

    /// <summary>Text encoder types the ComfyUI backend supports, from 'CLIPLoader.type'.</summary>
    public static List<string> ComfyEncoderTypes = [];

    /// <summary>Name of the built-in system prompt, and the selected value when the group is first enabled. A user prompt of the same name overrides it.</summary>
    public const string DefaultSystemPrompt = "Default";

    const string DefaultSystemPromptText = """
        You are an expert prompt engineer. Rewrite user prompts to be more descriptive while strictly preserving their core subject and intent.

        Guidelines:
        1. Structure: Keep structured inputs structured (enhance within fields). Convert natural language to detailed paragraphs.
        2. Details: Add concrete visual specifics - form, scale, textures, materials, lighting (quality, direction, color), shadows, spatial relationships, and environmental context.
        3. Text in Images: Put ALL text in quotation marks, matching the prompt's language. Always provide explicit quoted text for objects that would contain text in reality (signs, labels, screens, etc.) - without it, the model generates gibberish.

        Output only the revised prompt and nothing else.
        """;

    /// <summary>Name of the built-in captioning system prompt, used by the 'PE Caption' image button when the user left the selection on <see cref="DefaultSystemPrompt"/>.</summary>
    public const string CaptionSystemPrompt = "Caption";

    const string CaptionSystemPromptText = """
        You are an expert image captioner. Describe the provided image as a detailed text-to-image prompt that would recreate it.

        Guidelines:
        1. Subjects: Describe every main subject precisely - appearance, pose, expression, clothing, and actions.
        2. Scene: Describe the setting, background, and spatial relationships between elements.
        3. Visuals: Describe the medium and style (photo, painting, 3D render, ...), composition and framing, camera angle, lighting (quality, direction, color), color palette, and textures.
        4. Text in Images: Transcribe all visible text exactly, in quotation marks.
        5. Facts only: Describe only what is visible. Never guess or invent details.

        Output a single detailed paragraph, only the description and nothing else.
        """;

    /// <summary>Built-in system prompts, by name. A user prompt of the same name overrides one; deleting it restores the original.</summary>
    static readonly Dictionary<string, string> BuiltinSystemPrompts = new()
    {
        [DefaultSystemPrompt] = DefaultSystemPromptText,
        [CaptionSystemPrompt] = CaptionSystemPromptText
    };

    /// <summary>User generic-data key the user's system prompts are stored under, as a single JSON object of name to text.</summary>
    const string DataName = "prompt_enhancer";

    /// <summary>Folder of the official system prompts shipped with the extension ('Upsamplers/*.md'), that users can import into their own list.</summary>
    static string LibraryFolder;

    public override void OnPreInit()
    {
        ScriptFiles.Add("Assets/prompt_enhancer.js");
        StyleSheetFiles.Add("Assets/prompt_enhancer.css");
    }

    public override void OnInit()
    {
        LibraryFolder = $"{FilePath}Upsamplers";
        // Either text generation node enables the extension.
        ComfyUIBackendExtension.NodeToFeatureMap["TextGenerate"] = Feature;
        ComfyUIBackendExtension.NodeToFeatureMap["TextGenerateV2"] = Feature;
        ComfyUIBackendExtension.NodeToFeatureMap["LoadLoraTextEncoder"] = LoraTextEncoderFeature;
        ComfyUIBackendExtension.NodeToFeatureMap["TextDecensor"] = DecensorFeature;
        InstallableFeatures.RegisterInstallableFeature(new("Text Decensor", DecensorFeature, "https://github.com/HPPTS-MGNBR/ComfyUI-TextDecensor", "Hippotes",
            "This will install the Text Decensor ComfyUI node developed by Hippotes, based on freeweights by Jake K.\nIt makes the prompt upsampler refuse less, and is only used when you turn '[PE] Decensor' on.\nDo you wish to install?"));
        ComfyUIAPIAbstractBackend.AltCustomMetadataHandlers.Add(StoreMetadata);
        ComfyUIBackendExtension.RawObjectInfoParsers.Add(raw =>
        {
            if (ComfyUIBackendExtension.TryGetRequiredInputs(raw, "CLIPLoader", "type", out JToken types))
            {
                ComfyEncoderTypes = [.. types.Select(t => $"{t}")];
            }
            // The node map only holds one feature per node, and 'TextGenerateV2' already maps to the general one.
            if (raw.ContainsKey("TextGenerateV2"))
            {
                ComfyUIBackendExtension.FeaturesSupported.Add(TextGenerateV2Feature);
            }
            // Music models need several core nodes at once.
            if (MusicNodes.All(raw.ContainsKey))
            {
                ComfyUIBackendExtension.FeaturesSupported.Add(MusicNodesFeature);
            }
        });
        RegisterParams();
        T2IPromptHandling.PromptTagProcessors[IgnoreTag] = ProcessIgnoreTag;
        T2IPromptHandling.PromptTagLengthEstimators[IgnoreTag] = (data, _) => T2IPromptHandling.ProcessPromptLikeForLength(data);
        API.RegisterAPICall(PromptEnhancerListSystemPrompts, false, Permissions.BasicImageGeneration);
        API.RegisterAPICall(PromptEnhancerSaveSystemPrompt, true, PermEditSystemPrompts);
        API.RegisterAPICall(PromptEnhancerDeleteSystemPrompt, true, PermEditSystemPrompts);
        API.RegisterAPICall(PromptEnhancerListLibrary, false, Permissions.BasicImageGeneration);
        API.RegisterAPICall(PromptEnhancerGetLibraryPrompt, false, Permissions.BasicImageGeneration);
        API.RegisterAPICall(PromptEnhancerEnhancePromptWS, false, Permissions.BasicImageGeneration);
        API.RegisterAPICall(PromptEnhancerCaptionImageWS, false, Permissions.BasicImageGeneration);
        // After every stage (refiner, segments, video, ...) has encoded its prompts, and before post-cleanup at 200.
        WorkflowGenerator.AddStep(Apply, 150);
    }

    void RegisterParams()
    {
        Group = new("Prompt Enhancer", Toggles: true, Open: false);
        PromptUpsampler = T2IParamTypes.Register<string>(new("[PE] Prompt Upsampler", "Which LLM generates the enhanced prompt.\n'default' reuses the encoder the selected diffusion model already loads, at no extra VRAM cost - but only works if that encoder is an LLM (Qwen, Gemma, ...).\nOtherwise pick a file from your text encoders folder.",
            UseModelEncoder, Group: Group, FeatureFlag: Feature, OrderPriority: 1, GetValues: EncoderValues
            ));
        Loras = T2IParamTypes.Register<string>(new("[PE] LoRAs", "LoRAs applied to the prompt upsampler only (eg Ideogram 4's 'Magic Prompt' LoRA), never to the text encoder that encodes the prompt for the diffusion model.\nPick a LoRA to add it to the list, each one with its own strength.\nStored as 'name:strength,name:strength'.",
            "", IgnoreIf: "", Toggleable: true, Group: Group, FeatureFlag: Feature, OrderPriority: 1.5, Permission: Permissions.ModelParams
            ));
        Decensor = T2IParamTypes.Register<double>(new("[PE] Decensor", "Makes the prompt upsampler refuse less, never the text encoder that encodes the prompt for the diffusion model.\nThis is how much of the LLM's refusals to remove: 1 removes them entirely, lower values keep more warnings, higher ones may damage the text.\nThe first use of each LLM takes some more seconds, to find what makes it refuse.",
            "1", Min: 0, Max: 2, Step: 0.05, Toggleable: true, Group: Group, FeatureFlag: DecensorFeature, OrderPriority: 1.7
            ));
        SystemPrompt = T2IParamTypes.Register<string>(new("[PE] System Prompt", "Which system prompt instructs the prompt upsampler on how to rewrite your prompt.\n'None' sends your prompt through the LLM's own default template.\nUse the 'Edit' button to manage your system prompts.",
            DefaultSystemPrompt, Group: Group, FeatureFlag: Feature, OrderPriority: 2, GetValues: session => ["None", .. SystemPromptsFor(session?.User).Keys.OrderBy(k => k.ToLowerFast())]
            ));
        PromptImages = T2IParamTypes.Register<bool>(new("[PE] Use Images", "Also show the images of the generation to the prompt upsampler, so it can describe and build on them: the images attached to your prompt first, then the 'Init Image' and the 'Video End Image' (the first and last frames of an image-to-video generation).\nOnly works with vision-capable LLMs (Qwen3-VL, Gemma 3/4, ...).\nFollows the 'Text Encoded Image' setting for image sizing, except 'None', which is treated as 'Automatic' here.",
            "false", Group: Group, FeatureFlag: Feature, OrderPriority: 3
            ));
        // Was '[PE] Use Prompt Images' before it also showed the init and end images.
        T2IParamTypes.ParameterRemaps["peusepromptimages"] = PromptImages.Type.ID;
        EncoderType = T2IParamTypes.Register<string>(new("[PE] Encoder Type", "Which ComfyUI text encoder type to load an explicitly chosen prompt upsampler as.\nLeave off to use the same type the diffusion model loads its own text encoder with.",
            "stable_diffusion", Group: Group, FeatureFlag: Feature, OrderPriority: 4, IsAdvanced: true, Toggleable: true, GetValues: _ => ComfyEncoderTypes
            ));
        MaxLength = T2IParamTypes.Register<int>(new("[PE] Max Length", "Maximum length in tokens of the enhanced prompt.\nLeave off for the default, 4096.",
            "4096", Toggleable: true, Min: 1, Max: 32768, Group: Group, FeatureFlag: Feature, OrderPriority: 5, IsAdvanced: true
            ));
        Temperature = T2IParamTypes.Register<double>(new("[PE] Temperature", "Sampling temperature. Higher is more creative and less predictable.\nLeave off for the default, 0.7.",
            "0.7", Toggleable: true, Min: 0.01, Max: 2, Step: 0.05, Group: Group, FeatureFlag: Feature, OrderPriority: 6, IsAdvanced: true
            ));
        TopP = T2IParamTypes.Register<double>(new("[PE] Top P", "Nucleus sampling cutoff.\nLeave off for the default, 0.95.",
            "0.95", Toggleable: true, Min: 0, Max: 1, Step: 0.01, Group: Group, FeatureFlag: Feature, OrderPriority: 7, IsAdvanced: true
            ));
        TopK = T2IParamTypes.Register<int>(new("[PE] Top K", "How many candidate tokens to sample from. 0 disables.\nLeave off for the default, 64.",
            "64", Toggleable: true, Min: 0, Max: 1000, Group: Group, FeatureFlag: Feature, OrderPriority: 8, IsAdvanced: true
            ));
        MinP = T2IParamTypes.Register<double>(new("[PE] Min P", "Drops candidate tokens less likely than this fraction of the most likely one. 0 disables.\nLeave off for the default, 0.05.",
            "0.05", Toggleable: true, Min: 0, Max: 1, Step: 0.01, Group: Group, FeatureFlag: Feature, OrderPriority: 9, IsAdvanced: true
            ));
        RepetitionPenalty = T2IParamTypes.Register<double>(new("[PE] Repetition Penalty", "Penalizes tokens that were already generated. 1 disables.\nLeave off for the default, 1.05.",
            "1.05", Toggleable: true, Min: 0, Max: 5, Step: 0.01, Group: Group, FeatureFlag: Feature, OrderPriority: 10, IsAdvanced: true
            ));
        Thinking = T2IParamTypes.Register<bool>(new("[PE] Thinking", "Let the prompt upsampler reason before answering, if it supports a thinking mode.\nThe reasoning is saved to the image metadata, separately from the enhanced prompt.",
            "false", Group: Group, FeatureFlag: Feature, OrderPriority: 11, IsAdvanced: true
            ));
        SubPrompts = T2IParamTypes.Register<bool>(new("[PE] Process Sub-Prompts", "Also enhance confined sub-prompts (<region:>, <object:>, <segment:>, <refiner>, <video>, ...) - each one independently.\nOff by default, as it means one text generation pass per sub-prompt.",
            "false", Group: Group, FeatureFlag: Feature, OrderPriority: 12, IsAdvanced: true
            ));
    }

    /// <summary>Name markers of the text encoder families ComfyUI can actually run generation on (those whose model class derives from 'BaseGenerate').
    /// Everything else in a text encoders folder is an encoder-only model - T5, CLIP-L/G, LLaMA-3, GPT-OSS - which will error out if asked to generate.
    /// ComfyUI's object_info does not expose this, so name matching is the only cheap signal available.
    /// Used both to filter the encoder dropdown, and to check whether the diffusion model's own encoder files can generate.</summary>
    public static string[] GeneratorNameMarkers = ["gemma", "qwen", "ministral"];

    static bool IsGeneratorName(string name) => GeneratorNameMarkers.Any(name.ToLowerFast().Contains);

    /// <summary>Values for <see cref="PromptUpsampler"/>: generation-capable models from the user's clip folder.</summary>
    static List<string> EncoderValues(Session session)
    {
        IEnumerable<string> local = Program.T2IModelSets["Clip"].ListModelNamesFor(session).Where(IsGeneratorName);
        return [$"{UseModelEncoder}///Same as the diffusion model", .. local.OrderBy(m => m.ToLowerFast()).Select(m => $"{m}///{T2IParamTypes.CleanModelName(m)}")];
    }

    #region System prompt storage

    /// <summary>The user's own saved system prompts, by name.</summary>
    static JObject StoredSystemPrompts(User user)
    {
        string raw = user?.GetGenericData(DataName, "system_prompts");
        return string.IsNullOrWhiteSpace(raw) ? [] : raw.ParseToJson();
    }

    /// <summary>All system prompts available to the user, by name: the built-in ones, overridden or extended by their own.</summary>
    public static Dictionary<string, string> SystemPromptsFor(User user)
    {
        Dictionary<string, string> result = new(BuiltinSystemPrompts);
        foreach ((string name, JToken text) in StoredSystemPrompts(user))
        {
            result[name] = $"{text}";
        }
        return result;
    }

    static JObject SystemPromptsResponse(User user) => new() { ["prompts"] = JObject.FromObject(SystemPromptsFor(user)), ["builtins"] = JArray.FromObject(BuiltinSystemPrompts.Keys) };

    public static async Task<JObject> PromptEnhancerListSystemPrompts(Session session)
    {
        return SystemPromptsResponse(session.User);
    }

    public static async Task<JObject> PromptEnhancerSaveSystemPrompt(Session session,
        [API.APIParameter("Name of the system prompt.")] string name,
        [API.APIParameter("The system prompt text.")] string text,
        [API.APIParameter("Previous name, when renaming an existing system prompt.")] string oldName = "")
    {
        name = name?.Trim() ?? "";
        // '///' is the dropdown value/label separator, and 'None' is the reserved no-system-prompt value.
        if (name == "" || name == "None" || name.Contains("///"))
        {
            return new() { ["error"] = "Invalid system prompt name." };
        }
        JObject stored = StoredSystemPrompts(session.User);
        if (!string.IsNullOrWhiteSpace(oldName) && oldName != name)
        {
            stored.Remove(oldName);
        }
        stored[name] = text ?? "";
        session.User.SaveGenericData(DataName, "system_prompts", stored.ToString(Newtonsoft.Json.Formatting.None));
        return SystemPromptsResponse(session.User);
    }

    public static async Task<JObject> PromptEnhancerDeleteSystemPrompt(Session session,
        [API.APIParameter("Name of the system prompt to delete. Deleting a built-in one's name restores its original text.")] string name)
    {
        JObject stored = StoredSystemPrompts(session.User);
        stored.Remove(name ?? "");
        session.User.SaveGenericData(DataName, "system_prompts", stored.ToString(Newtonsoft.Json.Formatting.None));
        return SystemPromptsResponse(session.User);
    }

    /// <summary>Names of the official system prompts shipped in the library folder.</summary>
    static List<string> LibraryNames() => Directory.Exists(LibraryFolder)
        ? [.. Directory.EnumerateFiles(LibraryFolder, "*.md").Select(Path.GetFileNameWithoutExtension).OrderBy(n => n.ToLowerFast())]
        : [];

    public static async Task<JObject> PromptEnhancerListLibrary(Session session)
    {
        return new() { ["names"] = JArray.FromObject(LibraryNames()) };
    }

    public static async Task<JObject> PromptEnhancerGetLibraryPrompt(Session session,
        [API.APIParameter("Name of the library system prompt, as listed by 'PromptEnhancerListLibrary'.")] string name)
    {
        // Only names from the listing, so the request can't reach outside the folder.
        if (!LibraryNames().Contains(name))
        {
            return new() { ["error"] = "Unknown library system prompt." };
        }
        return new() { ["name"] = name, ["text"] = (await File.ReadAllTextAsync($"{LibraryFolder}/{name}.md")).Trim() };
    }

    #endregion

    /// <summary>Prompt functions that only produce text: resolved before text generation, and replaced by the enhanced text in the prompt box.</summary>
    public static HashSet<string> TextFunctions = ["wildcard", "wc", "random", "alternate", "alt", "fromto", "repeat", "var", "macro"];

    /// <summary>Prompt functions that define a variable or macro: resolved for text generation too, but also kept, silenced, so later sections can still use them.</summary>
    public static HashSet<string> DefinitionFunctions = ["setvar", "setmacro"];

    /// <summary>Prompt tag whose text goes to the diffusion model as-is, but is never shown to the prompt upsampler (eg a LoRA trigger phrase, boilerplate).</summary>
    public const string IgnoreTag = "peignore";

    /// <summary>The resolved texts of each generation's '&lt;peignore:...&gt;' tags, in prompt order.</summary>
    static readonly ConditionalWeakTable<T2IParamInput, List<string>> IgnoredTexts = new();

    /// <summary>Resolves a '&lt;peignore:...&gt;' tag to its plain text, which stays in the prompt, and remembers that text so <see cref="Apply"/> can keep it from the prompt upsampler.</summary>
    static string ProcessIgnoreTag(string data, T2IPromptHandling.PromptTagContext context)
    {
        string text = context.Parse(data).Trim();
        // Work around SwarmUI's PreparsePromptLikes passing Param="prompt" for negativeprompt too:
        // once the positive prompt finishes parsing (any tag resolved), original_prompt is set; if it had no tags at all, TopLevelTags is empty.
        bool isPositivePrompt = context.Input is not null
            && (context.Param is null || context.Param == T2IParamTypes.Prompt.Type.ID)
            && !context.Input.ExtraMeta.ContainsKey($"original_{T2IParamTypes.Prompt.Type.ID}")
            && TopLevelTags(context.Input.Get(T2IParamTypes.Prompt, "")).Count > 0;
        if (isPositivePrompt && text != "")
        {
            IgnoredTexts.GetOrCreateValue(context.Input).Add(text);
        }
        return text;
    }

    static bool IsBlank(string text) => text.All(c => char.IsWhiteSpace(c) || c == ',');

    static bool IsAsciiWordChar(char c) => char.IsAsciiLetterOrDigit(c) || c == '_';

    /// <summary>Finds an occurrence of <paramref name="part"/> in <paramref name="text"/> that doesn't split an ASCII word (eg 'art' inside 'cartoon').</summary>
    static int IndexOfIgnored(string text, string part, int startIndex)
    {
        bool checkStart = IsAsciiWordChar(part[0]), checkEnd = IsAsciiWordChar(part[^1]);
        int index = startIndex;
        while ((index = text.IndexOf(part, index, StringComparison.Ordinal)) >= 0)
        {
            bool startOk = !checkStart || index == 0 || !IsAsciiWordChar(text[index - 1]);
            int end = index + part.Length;
            bool endOk = !checkEnd || end == text.Length || !IsAsciiWordChar(text[end]);
            if (startOk && endOk)
            {
                return index;
            }
            index++;
        }
        return -1;
    }

    /// <summary>Takes the given ignored texts out of a prompt text: returns what the prompt upsampler gets, and the ignored texts found in it, split between those ahead of any other text and the rest.</summary>
    static (string Visible, List<string> Before, List<string> After) SplitIgnored(string text, List<string> ignored)
    {
        List<string> before = [], after = [];
        int searchFrom = 0;
        foreach (string part in ignored)
        {
            if (string.IsNullOrEmpty(part))
            {
                continue;
            }
            int index = IndexOfIgnored(text, part, searchFrom);
            if (index < 0 && searchFrom > 0)
            {
                index = IndexOfIgnored(text, part, 0);
            }
            if (index < 0)
            {
                continue;
            }
            (IsBlank(text[..index]) ? before : after).Add(part);
            text = text[..index] + text[(index + part.Length)..];
            searchFrom = index;
        }
        return (text.Trim().Trim(',').Trim(), before, after);
    }

    /// <summary>Joins two texts or text outputs with a space, in the workflow.</summary>
    static JArray Concat(WorkflowGenerator g, JToken first, JToken second) => [g.CreateNode("StringConcatenate", new JObject()
    {
        ["string_a"] = first,
        ["string_b"] = second,
        ["delimiter"] = " "
    }), 0];

    /// <summary>Lists the top-level '&lt;...&gt;' tags in a prompt (nested tags stay part of their parent), as (start, end) index ranges.</summary>
    static List<(int Start, int End)> TopLevelTags(string text)
    {
        List<(int, int)> tags = [];
        int depth = 0, start = 0;
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] == '<')
            {
                if (depth++ == 0)
                {
                    start = i;
                }
            }
            else if (text[i] == '>' && depth > 0 && --depth == 0)
            {
                tags.Add((start, i + 1));
            }
        }
        return tags;
    }

    /// <summary>Gets the lowercase prefix of a raw '&lt;prefix[predata]:data&gt;' tag.</summary>
    static string TagPrefix(string tag)
    {
        string inner = tag[1..^1];
        int end = inner.IndexOfAny([':', '[']);
        return (end < 0 ? inner : inner[..end]).Trim().ToLowerFast();
    }

    /// <summary>Rewrites a 'setvar'/'setmacro' tag in its silent form, which defines the value without inserting it in the prompt.</summary>
    static string SilenceDefinition(string tag)
    {
        string inner = tag[1..^1];
        int colon = inner.IndexOf(':');
        int bracket = inner.IndexOf('[');
        if (colon < 0 || bracket < 0 || bracket > colon)
        {
            return tag;
        }
        string name = inner[(bracket + 1)..colon].TrimEnd(']').Before(',');
        return $"<{inner[..bracket]}[{name},false]:{inner[(colon + 1)..]}>";
    }

    /// <summary>Enhances the prompt on its own, without generating an image, for the 'Enhance' button above the prompt box.
    /// Only the global text before the first section ('&lt;base&gt;', '&lt;segment:...&gt;', ...) is enhanced, sections are kept as-is after it.
    /// In that text, prompt functions are resolved first (see <see cref="TextFunctions"/>), and other tags (loras, presets, '&lt;peignore:...&gt;', ...) are kept out of the upsampler and put back: ahead of the enhanced text if they were ahead of any text, after it otherwise.</summary>
    public static async Task<JObject> PromptEnhancerEnhancePromptWS(Session session, WebSocket socket,
        [API.APIParameter("Raw mapping of the generate tab's current parameters, same format as 'GenerateText2Image'.")] JObject rawInput)
    {
        T2IParamInput input = T2IAPI.RequestToParams(session, rawInput);
        string prompt = input.Get(T2IParamTypes.Prompt, "");
        int sectionStart = PromptRegion.PartPrefixes.Select(p => prompt.IndexOf(p, StringComparison.OrdinalIgnoreCase)).Where(i => i >= 0).DefaultIfEmpty(prompt.Length).Min();
        string head = prompt[..sectionStart];
        string tail = prompt[sectionStart..].Trim();
        StringBuilder source = new();
        // Kept tags ahead of any text (eg a '<peignore:trigger phrase>') stay ahead of the enhanced text, the others go after it.
        List<string> keptBefore = [], kept = [];
        bool hasText = false;
        int last = 0;
        foreach ((int start, int end) in TopLevelTags(head))
        {
            source.Append(head[last..start]);
            hasText |= !IsBlank(head[last..start]);
            string tag = head[start..end];
            string prefix = TagPrefix(tag);
            if (TextFunctions.Contains(prefix) || DefinitionFunctions.Contains(prefix))
            {
                source.Append(tag);
            }
            if (TextFunctions.Contains(prefix))
            {
                hasText = true;
            }
            else
            {
                (hasText ? kept : keptBefore).Add(DefinitionFunctions.Contains(prefix) ? SilenceDefinition(tag) : tag);
            }
            last = end;
        }
        source.Append(head[last..]);
        // Same resolution as a real generation does, so wildcards follow the wildcard seed and variables work. Embeddings and the like a wildcard may pull in are dropped, they mean nothing to the encoder.
        string resolved = T2IPromptHandling.ProcessPromptLike(source.ToString(), new() { Input = input, Param = T2IParamTypes.Prompt.Type.ID }, false);
        resolved = System.Text.RegularExpressions.Regex.Replace(resolved ?? "", "\0[^\0]*\0end", "").Replace("\0", "").Trim();
        if (resolved == "")
        {
            return new() { ["error"] = "Nothing to enhance: the prompt has no text before its first section." };
        }
        // Parameters are left out of the input when the group is toggled off, so fall back to the built-in system prompt rather than none.
        if (!input.TryGet(SystemPrompt, out string _))
        {
            input.Set(SystemPrompt, DefaultSystemPrompt);
        }
        try
        {
            string enhanced = await RunStandalone(input, resolved, socket);
            JObject musicParams = null;
            if (enhanced is not null && MusicFieldsFor(input.Get(T2IParamTypes.Model, null)?.ModelClass?.CompatClass, input) is MusicField[] music)
            {
                (enhanced, musicParams) = ReadMusic(input, music, enhanced);
            }
            if (enhanced is not null)
            {
                enhanced = string.Join(" ", keptBefore.Append(enhanced).Concat(kept));
            }
            JObject response = PromptResponse(input, enhanced is null || tail == "" ? enhanced : $"{enhanced}\n{tail}");
            if (musicParams is not null)
            {
                response["params"] = musicParams;
            }
            return response;
        }
        catch (SwarmReadableErrorException ex)
        {
            return new() { ["error"] = ex.Message };
        }
    }

    /// <summary>Splits a music model's JSON, for the 'Enhance' button: the lyrics become the prompt, every other valid value is returned by parameter ID for the page to set (the caption as 'Text2Audio Style').
    /// The duration is left out when the user set one, as a generation would. Invalid values are left out too, so their parameter keeps its value.</summary>
    static (string Lyrics, JObject Params) ReadMusic(T2IParamInput input, MusicField[] fields, string text)
    {
        JObject json = FirstJsonObject(text);
        string lyrics = json is null ? null : CheckedMusicValue(JsonText(json, "lyrics"), fields.First(f => f.Key == "lyrics"));
        if (lyrics is null)
        {
            throw new SwarmUserErrorException("The prompt upsampler did not return a JSON object with 'lyrics', check that the system prompt is made for this music model.");
        }
        bool userDuration = input.TryGet(T2IParamTypes.Text2AudioDuration, out double _);
        JObject values = new();
        foreach (MusicField field in fields.Where(f => f.Key != "lyrics" && !(userDuration && f.ParamID == T2IParamTypes.Text2AudioDuration.Type.ID)))
        {
            if (CheckedMusicValue(JsonText(json, field.Key), field) is string value)
            {
                values[field.ParamID] = value;
            }
        }
        return (lyrics, values);
    }

    /// <summary>Describes an image as a prompt, for the 'PE Caption' image button.
    /// Uses the built-in captioning system prompt, unless the user picked a system prompt other than <see cref="DefaultSystemPrompt"/>.</summary>
    public static async Task<JObject> PromptEnhancerCaptionImageWS(Session session, WebSocket socket,
        [API.APIParameter("Raw mapping of the generate tab's current parameters, same format as 'GenerateText2Image', plus 'pe_caption_image': the image to caption, as a data URL.")] JObject rawInput)
    {
        string imageData = $"{rawInput["pe_caption_image"]}";
        rawInput.Remove("pe_caption_image");
        if (!imageData.StartsWith("data:image/"))
        {
            return new() { ["error"] = "No image to caption." };
        }
        T2IParamInput input = T2IAPI.RequestToParams(session, rawInput);
        if (input.Get(SystemPrompt, DefaultSystemPrompt) == DefaultSystemPrompt)
        {
            input.Set(SystemPrompt, CaptionSystemPrompt);
        }
        // The captioned image is the only image the encoder sees, whatever is attached to the prompt box or set as init/end image.
        Image captioned;
        try
        {
            captioned = (Image)ImageFile.FromDataString(imageData);
        }
        catch (Exception ex)
        {
            Logs.Debug($"[PromptEnhancer] Invalid caption image data URL: {ex.Message}");
            return new() { ["error"] = "Invalid image data." };
        }
        input.Set(T2IParamTypes.PromptImages, [captioned]);
        input.Remove(T2IParamTypes.InitImage);
        input.Remove(T2IParamTypes.VideoEndImage);
        input.Set(PromptImages, true);
        try
        {
            return PromptResponse(input, await RunStandalone(input, "Describe this image.", socket));
        }
        catch (SwarmReadableErrorException ex)
        {
            return new() { ["error"] = ex.Message };
        }
    }

    /// <summary>Runs a single text generation outside of any image generation: loads the model's encoder exactly as a generation would, then runs only the 'TextGenerate' node (Comfy skips the loader nodes nothing depends on).
    /// Goes through Swarm's backend queue like a generation: same backend selection, waits its turn, shows in the session's generation count, and stops on Interrupt. Returns null when interrupted.
    /// Sends '{"status": "running"}' on the socket once ComfyUI actually starts the workflow, past any wait for a backend.</summary>
    static async Task<string> RunStandalone(T2IParamInput input, string prompt, WebSocket socket)
    {
        T2IModel model = input.Get(T2IParamTypes.Model, null) ?? throw new SwarmUserErrorException("No model selected.");
        // A random seed per click when the seed is left at -1, so re-clicking gives a new result.
        input.LockSeeds();
        using Session.GenClaim claim = input.SourceSession.Claim(gens: 1);
        Func<BackendHandler.T2IBackendData, bool> matcher = T2IEngine.BackendMatcherFor(input);
        T2IBackendAccess access;
        claim.Extend(backendWaits: 1);
        try
        {
            // No model given: the diffusion model doesn't need loading, only its text encoder is used.
            access = await Program.Backends.GetNextT2IBackend(TimeSpan.FromMinutes(Program.ServerSettings.Backends.PerRequestTimeoutMinutes), null, input,
                filter: b => matcher(b) && b.Backend is ComfyUIAPIAbstractBackend comfy && comfy.SupportedFeatures.Contains(Feature), session: input.SourceSession, cancel: claim.InterruptToken);
        }
        catch (TimeoutException)
        {
            throw new SwarmUserErrorException("Timeout! All backends are occupied with other tasks.");
        }
        finally
        {
            claim.Complete(backendWaits: 1);
        }
        using (access)
        {
            if (claim.ShouldCancel || access?.Backend is not ComfyUIAPIAbstractBackend backend)
            {
                return null;
            }
            claim.Extend(liveGens: 1);
            WorkflowGenerator g = new() { UserInput = input, ModelFolderFormat = backend.ModelFolderFormat, Features = [.. backend.SupportedFeatures], Workflow = [] };
            g.FinalLoadedModel = model;
            g.FinalLoadedModelList = [model];
            (g.FinalLoadedModel, g.CurrentModel, g.CurrentTextEnc, g.CurrentVae) = g.CreateModelLoader(model, "Base", "4", sectionId: T2IParamInput.SectionID_BaseOnly);
            SaveMetadata(g, "enhanced_prompt", Enhance(g, Prepare(g, g.CurrentTextEnc.Path), prompt, "enhanced_prompt", g.CurrentTextEnc.Path));
            Task started = null;
            input.ReceiveRawBackendData = (type, data) =>
            {
                if (started is null && type == "comfy_websocket" && data.Length >= 16 && data.Length < 4096 && data[0] == '{' && Encoding.ASCII.GetString(data, 0, Math.Min(48, data.Length)).Contains("execution_start"))
                {
                    started = socket.SendJson(new JObject() { ["status"] = "running" }, API.WebsocketTimeout);
                }
            };
            await backend.AwaitJobLive(g.Workflow.ToString(), "0", _ => { }, input, claim.InterruptToken);
            if (started is not null)
            {
                await started;
            }
        }
        if (claim.ShouldCancel)
        {
            return null;
        }
        if (input.ExtraMeta.GetValueOrDefault(EnhancedPromptMeta) is not string text || string.IsNullOrWhiteSpace(text))
        {
            string hint = input.Get(Thinking, false) ? $" (thinking likely exhausted [PE] Max Length = {input.Get(MaxLength, 4096)} — try raising it or turning off [PE] Thinking)" : "";
            throw new SwarmUserErrorException($"The prompt upsampler returned no text{hint}.");
        }
        return text;
    }

    /// <summary>Builds a button API response: the new prompt, or an interruption marker, plus any prompt parser warnings (missing wildcard, ...) the way Swarm reports them in image metadata.</summary>
    static JObject PromptResponse(T2IParamInput input, string prompt)
    {
        JObject result = prompt is null ? new() { ["interrupted"] = true } : new() { ["prompt"] = prompt };
        if (input.ExtraMeta.GetValueOrDefault("parser_warnings") is List<string> warnings && warnings.Any())
        {
            result["parser_warnings"] = JArray.FromObject(warnings);
        }
        return result;
    }

    /// <summary>Everything a 'TextGenerate' node needs beyond the prompt itself, resolved once per generation.
    /// <see cref="Clip"/> is an explicitly chosen encoder, or null to use the diffusion model's own encoder as each prompt's encode node gets it.
    /// <see cref="Loras"/> and <see cref="DecensorStrength"/> are applied to whichever encoder each 'TextGenerate' node uses.</summary>
    public record class Setup(JArray Clip, JObject Inputs, List<(T2IModel Lora, double Strength)> Loras)
    {
        /// <summary>Strength of the 'TextDecensor' node, 0 for no such node.</summary>
        public double DecensorStrength;

        /// <summary>Encoders already patched by <see cref="PatchEncoder"/>, by the encoder output they patch, so each one is only patched once.</summary>
        public Dictionary<string, JArray> PatchedClips = [];

        /// <summary>Line added after each prompt to enhance, giving the duration of a video generation (see <see cref="VideoDurationNote"/>) or the duration set for a music model (see <see cref="AudioDurationNote"/>). Null for none.</summary>
        public string DurationNote;
    }

    /// <summary>Enhances the global prompt wherever it got encoded, and optionally every sub-prompt, each as its own independent generation.
    /// Sections that Swarm appends to the global prompt for a given stage (&lt;base&gt;, &lt;refiner&gt;, ...) are kept separate from it: the global prompt is enhanced once and reused, the section is appended after.</summary>
    static void Apply(WorkflowGenerator g)
    {
        // The whole group toggles at once, so any one parameter being present means the feature is on.
        if (!g.UserInput.TryGet(PromptUpsampler, out string _))
        {
            return;
        }
        PromptRegion regions = new(g.UserInput.Get(T2IParamTypes.Prompt, ""));
        string global = regions.GlobalPrompt.Trim();
        if (MusicFieldsFor(g.CurrentCompat(), g.UserInput) is MusicField[] music)
        {
            // Sub-prompts mean nothing to a music model, but reading the setting keeps it out of the 'unused_parameters' metadata, so reusing the parameters restores it.
            g.UserInput.Get(SubPrompts, false);
            ApplyMusic(g, music, global);
            return;
        }
        HashSet<string> suffixes = NonEmpty([regions.BasePrompt, regions.RefinerPrompt, regions.PixelDecoderPrompt]);
        HashSet<string> subPrompts = g.UserInput.Get(SubPrompts, false)
            ? NonEmpty([.. regions.Parts.Where(p => p.Type != PromptRegion.PartType.ClearSegment).Select(p => p.Prompt), regions.BackgroundPrompt, regions.VideoPrompt, regions.VideoSwapPrompt, .. suffixes])
            : [];
        Setup setup = null;
        Dictionary<string, JArray> enhanced = [];
        int subIndex = 0;
        List<string> ignored = IgnoredTexts.TryGetValue(g.UserInput, out List<string> ignoredTexts) ? ignoredTexts : [];
        // Prompts containing '<bbox:...>' are rewritten by ProcessPromptForModel before encoding, so match both raw and model-processed forms.
        HashSet<string> globalVariants = [global];
        if (global.ToLowerFast().Contains("<bbox"))
        {
            int w = g.UserInput.GetImageWidth(), h = g.UserInput.GetImageHeight();
            globalVariants.Add(T2IPromptHandling.ProcessPromptForModel(global, g.FinalLoadedModel, w, h).Trim());
            if (g.UserInput.TryGet(T2IParamTypes.RefinerUpscale, out double refScale) && refScale != 1)
            {
                int rw = (int)Math.Round(w * refScale) / 16 * 16, rh = (int)Math.Round(h * refScale) / 16 * 16;
                globalVariants.Add(T2IPromptHandling.ProcessPromptForModel(global, g.FinalLoadedModel, rw, rh).Trim());
            }
        }
        // 'clip' is the text encoder the encode node being replaced uses - the latest one, with LoRAs and other patches applied. A text enhanced once is reused by later nodes.
        // '<peignore:...>' texts are kept from the upsampler, then put back: ahead of the enhanced text if they were ahead of any other text, after it otherwise.
        JToken enhance(string text, JArray clip, bool isGlobal = false)
        {
            (string visible, List<string> before, List<string> after) = SplitIgnored(text, ignored);
            if (visible == "")
            {
                return text;
            }
            string metaKey = null;
            if (!enhanced.TryGetValue(visible, out JArray result))
            {
                setup ??= Prepare(g, clip);
                metaKey = isGlobal || globalVariants.Contains(text) ? "enhanced_prompt" : $"enhanced_subprompt_{LetterIndex(subIndex++)}";
                result = Enhance(g, setup, visible, metaKey, clip);
                enhanced[visible] = result;
            }
            JToken full = result;
            if (before.Any())
            {
                full = Concat(g, string.Join(" ", before), full);
            }
            if (after.Any())
            {
                full = Concat(g, full, string.Join(" ", after));
            }
            // The metadata shows the full text the encoder gets, '<peignore:...>' texts included, saved once per enhanced text.
            if (metaKey is not null)
            {
                SaveMetadata(g, metaKey, full);
            }
            return full;
        }
        static void setKeys(JObject target, string[] keys, JToken value)
        {
            for (int i = 0; i < keys.Length; i++)
            {
                target[keys[i]] = i == 0 ? value : value.DeepClone();
            }
        }
        // Encode nodes are created with dynamic IDs across many workflow steps, so match them by their text instead. Snapshot, since enhancing adds nodes.
        foreach (JToken node in g.Workflow.Values().ToArray())
        {
            if (!TryGetPromptInputs(node, out JObject inputs, out string[] textKeys, out string text))
            {
                continue;
            }
            text = text.Trim();
            if (text == "")
            {
                continue;
            }
            JArray clip = inputs["clip"] as JArray;
            if (globalVariants.Contains(text))
            {
                setKeys(inputs, textKeys, enhance(text, clip, isGlobal: true));
            }
            // Swarm joins them as "{global} {section}", but the global text keeps whatever whitespace (eg a newline) preceded the section tag, so only match on the trimmed parts.
            else if (globalVariants.FirstOrDefault(gv => gv != "" && text.StartsWith(gv) && suffixes.Contains(text[gv.Length..].Trim())) is string matchedGlobal)
            {
                string suffix = text[matchedGlobal.Length..].Trim();
                setKeys(inputs, textKeys, Concat(g, enhance(matchedGlobal, clip, isGlobal: true), subPrompts.Contains(suffix) ? enhance(suffix, clip) : suffix));
            }
            else if (subPrompts.Contains(text))
            {
                setKeys(inputs, textKeys, enhance(text, clip));
            }
        }
        if (enhanced.Any())
        {
            TrackEnhancementTime(g.UserInput, [.. enhanced.Values.Select(v => $"{v[0]}")]);
        }
    }

    /// <summary>Metadata name of the enhanced main prompt.</summary>
    public const string EnhancedPromptMeta = "Enhanced Prompt";

    /// <summary>Metadata name of the user's prompt for a music model, whose saved prompt is replaced by the lyrics the upsampler wrote.</summary>
    public const string PreEnhancementPromptMeta = "Pre-Enhancement Prompt";

    /// <summary>Metadata name of the total text generation time.</summary>
    public const string EnhancementTimeMeta = "Enhancement Time";

    /// <summary>Node ID prefix of our 'TextGenerate' nodes, as '{prefix}:{number}'. ComfyUI streams the text being generated on the metadata channel, as the node ID directly followed by the text so far.
    /// Swarm splits that at the first colon, and logs every message without a colon in its first 200 characters as invalid, ahead of any handler.
    /// With this ID the colon always comes right after the prefix, so every message reaches <see cref="StoreMetadata"/> under this key, and is dropped there.</summary>
    public const string TextProgressKey = "pe_text_progress";

    /// <summary>Stores the texts our 'SwarmAddSaveMetadataWS' nodes send back under a readable name (eg 'Enhanced Sub-Prompt A Thinking'), rather than Swarm's default 'custom_enhanced_subprompt_a_thinking'.
    /// Only the letters of a metadata name are kept when Swarm builds output paths, which the sub-prompt letters keep distinct.</summary>
    static bool StoreMetadata(T2IParamInput input, string key, string value)
    {
        // What our 'TextGenerate' nodes stream while they write (see TextProgressKey).
        if (key == TextProgressKey)
        {
            return true;
        }
        if (key.StartsWith(MusicMetaPrefix))
        {
            StoreMusicValue(input, key[MusicMetaPrefix.Length..], value);
            return true;
        }
        System.Text.RegularExpressions.Match match = System.Text.RegularExpressions.Regex.Match(key, "^enhanced_(prompt|subprompt_([a-z]+))(_thinking)?$");
        if (!match.Success)
        {
            return false;
        }
        string name = match.Groups[2].Success ? $"Enhanced Sub-Prompt {match.Groups[2].Value.ToUpperInvariant()}" : EnhancedPromptMeta;
        string trimmed = value.Trim();
        input.ExtraMeta[match.Groups[3].Success ? $"{name} Thinking" : name] = trimmed;
        if (!match.Groups[3].Success && trimmed == "" && input.Get(Thinking, false))
        {
            Logs.Warning($"Prompt Enhancer: '{name}' came back empty — thinking likely exhausted [PE] Max Length ({input.Get(MaxLength, 4096)}). Raise [PE] Max Length or disable [PE] Thinking.");
        }
        return true;
    }

    /// <summary>Sets a music field sent back from the workflow as the generation's own parameter ('Text2Audio Style', 'Text2Audio BPM', ...), checked the same way the workflow did, so it's the value the model got.
    /// It is then saved with the generation's parameters, marked used, and 'Reuse Parameters' restores it.
    /// The lyrics replace the prompt, the user's request having been kept under <see cref="PreEnhancementPromptMeta"/> when the workflow was built (see ApplyMusic).</summary>
    static void StoreMusicValue(T2IParamInput input, string key, string text)
    {
        if (MusicFieldsFor(input.Get(T2IParamTypes.Model, null)?.ModelClass?.CompatClass, input)?.FirstOrDefault(f => f.Key == key) is not MusicField field
            || !T2IParamTypes.TryGetType(field.ParamID, out T2IParamType type, input))
        {
            return;
        }
        string value = CheckedMusicValue(text, field) ?? field.Fallback;
        input.Set(type, field.Pattern is null && field.Range is null ? value.Trim() : value);
        input.ParamsQueried.Add(type.ID);
    }

    /// <summary>The 'TextGenerate' node IDs being timed for each generation request, so rebuilding a workflow for the same request doesn't wrap its backend data handler twice.</summary>
    static readonly ConditionalWeakTable<T2IParamInput, HashSet<string>> TimedNodes = new();

    /// <summary>Times the 'TextGenerate' nodes from the raw websocket events Swarm forwards during the job: a node runs from its 'executing' event until the next one.
    /// The total goes to the image metadata as 'Enhancement Time', set before the image is saved since text generation runs ahead of sampling.</summary>
    static void TrackEnhancementTime(T2IParamInput input, HashSet<string> nodeIds)
    {
        if (TimedNodes.TryGetValue(input, out HashSet<string> existing))
        {
            existing.Clear();
            existing.UnionWith(nodeIds);
            return;
        }
        TimedNodes.Add(input, nodeIds);
        Action<string, byte[]> prior = input.ReceiveRawBackendData;
        bool running = false;
        long started = 0, total = 0;
        input.ReceiveRawBackendData = (type, data) =>
        {
            prior?.Invoke(type, data);
            // Only the small JSON status frames, never the binary image ones.
            if (type != "comfy_websocket" || data.Length < 16 || data.Length > 4096 || data[0] != '{')
            {
                return;
            }
            string head = Encoding.ASCII.GetString(data, 0, Math.Min(48, data.Length));
            if (head.Contains("execution_cached") && !running && total == 0)
            {
                JArray cached = Utilities.ParseToJson(Encoding.UTF8.GetString(data))["data"]?["nodes"] as JArray;
                if (cached is not null && cached.Any(n => nodeIds.Contains($"{n}")))
                {
                    input.ExtraMeta[EnhancementTimeMeta] = "cached";
                }
                return;
            }
            if (!head.Contains("\"executing\""))
            {
                return;
            }
            long now = Environment.TickCount64;
            if (running)
            {
                total += now - started;
                running = false;
                double sec = total / 1000.0;
                input.ExtraMeta[EnhancementTimeMeta] = sec > 120
                    ? string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{sec / 60:0.00} min")
                    : string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{sec:0.00} sec");
            }
            string node = $"{Utilities.ParseToJson(Encoding.UTF8.GetString(data))["data"]?["node"]}";
            if (nodeIds.Contains(node))
            {
                running = true;
                started = now;
            }
        };
    }

    /// <summary>0 = "a", 25 = "z", 26 = "aa", ... Metadata keys get reduced to their letters when Swarm builds output paths, so numbered keys would collide there.</summary>
    static string LetterIndex(int index) => index < 26 ? $"{(char)('a' + index)}" : LetterIndex(index / 26 - 1) + (char)('a' + index % 26);

    static HashSet<string> NonEmpty(IEnumerable<string> texts) => [.. texts.Select(t => t?.Trim()).Where(t => !string.IsNullOrEmpty(t))];

    /// <summary>Gets the raw prompt text and input key(s) out of a text encode node (including CLIPTextEncodeSDXL's text_g/text_l), if it has one that hasn't already been replaced by a link.</summary>
    static bool TryGetPromptInputs(JToken node, out JObject inputs, out string[] textKeys, out string text)
    {
        (inputs, textKeys, text) = (null, null, null);
        if (node is not JObject obj || obj["inputs"] is not JObject nodeInputs || nodeInputs["clip"] is not JArray)
        {
            return false;
        }
        if (nodeInputs["prompt"] is JValue { Type: JTokenType.String } promptVal)
        {
            (inputs, textKeys, text) = (nodeInputs, ["prompt"], $"{promptVal}");
            return true;
        }
        if (nodeInputs["text"] is JValue { Type: JTokenType.String } textVal)
        {
            (inputs, textKeys, text) = (nodeInputs, ["text"], $"{textVal}");
            return true;
        }
        if (nodeInputs["text_g"] is JValue { Type: JTokenType.String } textG)
        {
            string val = $"{textG}";
            string[] keys = nodeInputs["text_l"] is JValue { Type: JTokenType.String } textL && $"{textL}" == val ? ["text_g", "text_l"] : ["text_g"];
            (inputs, textKeys, text) = (nodeInputs, keys, val);
            return true;
        }
        return false;
    }

    /// <summary>True if a node input key holds a text encoder filename (eg 'clip_name', 'clip_name1', or 'text_encoder' on LTXAVTextEncoderLoader).</summary>
    static bool IsClipNameInput(string name) => name.StartsWith("clip_name") || name == "text_encoder";

    /// <summary>Follows 'clip' inputs upstream from the given text encoder output, to the node that loads the encoder files. Null if it isn't a separate encoder loader (eg a checkpoint).</summary>
    static JObject FindClipLoader(WorkflowGenerator g, JArray clip)
    {
        for (int depth = 0; depth < 32 && clip is not null; depth++)
        {
            if (g.Workflow[$"{clip[0]}"] is not JObject node || node["inputs"] is not JObject inputs)
            {
                return null;
            }
            if (inputs.Properties().Any(p => IsClipNameInput(p.Name)))
            {
                return inputs;
            }
            clip = inputs["clip"] as JArray;
        }
        return null;
    }

    /// <summary>Resolves the prompt upsampler, system prompt, and sampling values for this generation.
    /// 'modelClip' is the diffusion model's text encoder at the first prompt to enhance, whose loader type an explicitly chosen upsampler reuses.</summary>
    static Setup Prepare(WorkflowGenerator g, JArray modelClip)
    {
        string encoderChoice = g.UserInput.Get(PromptUpsampler, UseModelEncoder);
        JArray clip = null;
        if (encoderChoice != UseModelEncoder)
        {
            if (g.UserInput.SourceSession?.User is User user && !user.HasPermission(Permissions.ModelParams))
            {
                throw new SwarmUserErrorException("Prompt Enhancer: you do not have permission to select a custom prompt upsampler model.");
            }
            JObject baseLoader = FindClipLoader(g, modelClip ?? g.CurrentTextEnc.Path);
            string clipName = Program.T2IModelSets["Clip"].Models.TryGetValue(encoderChoice, out T2IModel encoderModel)
                ? encoderModel.ToString(g.ModelFolderFormat)
                : (string.IsNullOrEmpty(g.ModelFolderFormat) ? encoderChoice : encoderChoice.Replace("/", g.ModelFolderFormat));
            string loaderType = encoderChoice.EndsWith(".gguf", StringComparison.OrdinalIgnoreCase) ? "CLIPLoaderGGUF" : "CLIPLoader";
            string loader = g.CreateNode(loaderType, new JObject()
            {
                ["clip_name"] = clipName,
                // Load it the same way the diffusion model loads its own encoder, unless told otherwise.
                ["type"] = g.UserInput.Get(EncoderType, null) ?? $"{baseLoader?["type"] ?? "stable_diffusion"}"
            });
            clip = [loader, 0];
        }
        string choice = g.UserInput.Get(SystemPrompt, "None");
        string system = choice == "None" ? null : SystemPromptsFor(g.UserInput.SourceSession?.User).GetValueOrDefault(choice)?.Trim();
        if (string.IsNullOrWhiteSpace(system))
        {
            system = null;
        }
        // The wildcard seed when the user set one, the image seed otherwise. Never negative - Comfy rejects -1 here.
        // (Not T2IParamInput.GetWildcardSeed(), which has the side effect of writing the wildcard seed back onto the user input.)
        long seed = g.UserInput.TryGet(T2IParamTypes.WildcardSeed, out long wildcardSeed) && wildcardSeed >= 0 ? wildcardSeed : g.UserInput.Get(T2IParamTypes.Seed, 0);
        // Inputs nested in the dynamic 'sampling_mode' combo are addressed by their full path in the API format.
        JObject inputs = new()
        {
            ["max_length"] = g.UserInput.Get(MaxLength, 4096),
            ["sampling_mode"] = "on",
            ["sampling_mode.temperature"] = g.UserInput.Get(Temperature, 0.7),
            ["sampling_mode.top_k"] = g.UserInput.Get(TopK, 64),
            ["sampling_mode.top_p"] = g.UserInput.Get(TopP, 0.95),
            ["sampling_mode.min_p"] = g.UserInput.Get(MinP, 0.05),
            ["sampling_mode.repetition_penalty"] = g.UserInput.Get(RepetitionPenalty, 1.05),
            ["sampling_mode.seed"] = Math.Max(seed, 0),
            ["thinking"] = g.UserInput.Get(Thinking, false),
            ["use_default_template"] = true
        };
        bool v2 = g.Features.Contains(TextGenerateV2Feature);
        if (v2)
        {
            inputs["sampling_mode.presence_penalty"] = 0.0;
        }
        if (g.UserInput.Get(PromptImages, false))
        {
            List<JArray> images = [.. LoadPromptImages(g), .. LoadFrameImages(g)];
            if (v2)
            {
                // One autogrow input per image, so each keeps its own size.
                for (int i = 0; i < images.Count && i < MaxV2Images; i++)
                {
                    inputs[$"images.image{i + 1}"] = images[i];
                }
            }
            else if (images.Any())
            {
                // The old node takes a single batch.
                inputs["image"] = images.Skip(1).Aggregate(images[0], (batch, image) => new JArray(g.CreateNode("ImageBatch", new JObject() { ["image1"] = batch, ["image2"] = image }), 0));
            }
        }
        // The encoder's tokenizer swaps this in for its own system turn, keeping its native chat template (and so thinking mode and image tokens) intact.
        if (system is not null)
        {
            string systemNode = g.CreateNode("PrimitiveStringMultiline", new JObject() { ["value"] = system });
            inputs["system_prompt"] = new JArray(systemNode, 0);
        }
        return new(clip, inputs, ParseLoras(g.UserInput.Get(Loras, ""), g.UserInput.SourceSession?.User))
        {
            DecensorStrength = g.UserInput.Get(Decensor, 0),
            DurationNote = VideoDurationNote(g) ?? AudioDurationNote(g)
        };
    }

    /// <summary>Parses a '[PE] LoRAs' value ('name:strength,name:strength') into the LoRA models it names. A missing strength means 1, a zero one skips the LoRA.</summary>
    static List<(T2IModel, double)> ParseLoras(string raw, User user)
    {
        T2IModelHandler handler = Program.T2IModelSets["LoRA"];
        List<(T2IModel, double)> result = [];
        foreach (string entry in raw.SplitFast(',').Select(e => e.Trim()).Where(e => e != ""))
        {
            // The strength is after the last colon, so a colon in the name itself is fine.
            int colon = entry.LastIndexOf(':');
            string name = colon < 0 ? entry : entry[..colon].Trim();
            double strength = 1;
            if (colon >= 0 && (!double.TryParse(entry[(colon + 1)..].Trim(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out strength)
                || !double.IsFinite(strength) || strength < -100 || strength > 100))
            {
                throw new SwarmUserErrorException($"Prompt Enhancer: invalid strength for LoRA '{name}'.");
            }
            if ((!handler.Models.TryGetValue($"{name}.safetensors", out T2IModel lora) && !handler.Models.TryGetValue(name, out lora))
                || (user is not null && !user.IsAllowedModel(lora.Name)))
            {
                throw new SwarmUserErrorException($"Prompt Enhancer: LoRA '{name}' not found.");
            }
            if (strength != 0)
            {
                result.Add((lora, strength));
            }
        }
        return result;
    }

    /// <summary>Most rows a 'LoadLoraTextEncoder' node takes.</summary>
    const int MaxLorasPerNode = 20;

    /// <summary>Applies the setup's decensoring, then its LoRAs, to a text encoder output, for text generation only: the encode nodes keep the encoder as it was.</summary>
    static JArray PatchEncoder(WorkflowGenerator g, Setup setup, JArray clip)
    {
        string key = $"{clip[0]}/{clip[1]}";
        if (!setup.PatchedClips.TryGetValue(key, out JArray patched))
        {
            patched = ApplyLoras(g, setup, ApplyDecensor(g, setup, clip));
            setup.PatchedClips[key] = patched;
        }
        return patched;
    }

    /// <summary>Adds the 'TextDecensor' node after a text encoder output, if the setup asks for it.</summary>
    static JArray ApplyDecensor(WorkflowGenerator g, Setup setup, JArray clip)
    {
        if (setup.DecensorStrength == 0)
        {
            return clip;
        }
        return [g.CreateNode("TextDecensor", new JObject()
        {
            ["clip"] = clip.DeepClone(),
            ["strength"] = setup.DecensorStrength,
            ["mode"] = "project"
        }), 0];
    }

    /// <summary>Applies the setup's LoRAs to a text encoder output.
    /// Uses 'LoadLoraTextEncoder' when the backend has it, else a 'LoraLoader' chain fed the current diffusion model at strength 0, of which only the encoder output is used.</summary>
    static JArray ApplyLoras(WorkflowGenerator g, Setup setup, JArray clip)
    {
        JArray patched = clip;
        if (g.Features.Contains(LoraTextEncoderFeature))
        {
            for (int start = 0; start < setup.Loras.Count; start += MaxLorasPerNode)
            {
                JObject inputs = new() { ["clip"] = patched.DeepClone() };
                for (int i = 0; i < MaxLorasPerNode && start + i < setup.Loras.Count; i++)
                {
                    (T2IModel lora, double strength) = setup.Loras[start + i];
                    inputs[$"loras.{i}.lora_name"] = lora.ToString(g.ModelFolderFormat);
                    inputs[$"loras.{i}.strength"] = strength;
                    inputs[$"loras.{i}.enabled"] = true;
                }
                patched = [g.CreateNode("LoadLoraTextEncoder", inputs), 0];
            }
        }
        else
        {
            foreach ((T2IModel lora, double strength) in setup.Loras)
            {
                string loader = g.CreateNode("LoraLoader", new JObject()
                {
                    ["model"] = g.CurrentModel.Path.DeepClone(),
                    ["clip"] = patched.DeepClone(),
                    ["lora_name"] = lora.ToString(g.ModelFolderFormat),
                    ["strength_model"] = 0,
                    ["strength_clip"] = strength
                });
                patched = [loader, 1];
            }
        }
        return patched;
    }

    /// <summary>Most image inputs 'TextGenerateV2' has ('images.image1' to 'images.image50').</summary>
    const int MaxV2Images = 50;

    /// <summary>Loads all the prompt images, sized the same way Swarm sizes images it feeds to text encoders.
    /// 'Text Encoded Image' set to 'None' only keeps the images from the diffusion model's encoder: asking for prompt images here overrides it, with the automatic sizing.</summary>
    static List<JArray> LoadPromptImages(WorkflowGenerator g)
    {
        bool bypassNone = g.UserInput.Get(ComfyUIBackendExtension.TextEncodedImage, "auto") == "none";
        if (bypassNone)
        {
            g.UserInput.Remove(ComfyUIBackendExtension.TextEncodedImage);
        }
        try
        {
            List<JArray> images = [];
            for (int i = 0; g.GetPromptImage(true, true, i) is JArray image; i++)
            {
                images.Add(image);
            }
            return images;
        }
        finally
        {
            if (bypassNone)
            {
                g.UserInput.Set(ComfyUIBackendExtension.TextEncodedImage, "none");
            }
        }
    }

    /// <summary>Loads the init image and the video end image, which are the first and last frames of an image-to-video generation (FL2VA, L2VA, ...).
    /// They come after the prompt images, so those keep their 'Picture N' numbering. Sized like the prompt images: as loaded, unless 'Text Encoded Image' asks for a fixed size.
    /// In a generation, the nodes Swarm already created to load them are reused; only the 'PE Enhance' button's workflow loads them itself.</summary>
    static List<JArray> LoadFrameImages(WorkflowGenerator g)
    {
        int target = g.UserInput.Get(ComfyUIBackendExtension.TextEncodedImage, "auto") switch
        {
            "small" => 384,
            "large" => 1024,
            _ => 0
        };
        // Keeps the image's own aspect ratio, as 'GetPromptImage' does.
        JArray sized(JArray image, (int Width, int Height) actual)
        {
            if (target == 0)
            {
                return image;
            }
            (int width, int height) = Utilities.ResToModelFit(actual.Width, actual.Height, target * target, precision: 1);
            return [g.CreateNode("ImageScale", new JObject()
            {
                ["image"] = image,
                ["width"] = width,
                ["height"] = height,
                ["crop"] = "disabled",
                ["upscale_method"] = "lanczos"
            }), 0];
        }
        List<JArray> images = [];
        if (FrameImage(g, T2IParamTypes.InitImage) is Image init)
        {
            // Swarm loads the init image as node '15', resized to the generation's resolution.
            JArray loaded = g.Workflow.ContainsKey("15") ? ["15", 0] : g.LoadImage(init, "${initimage}", true).Path;
            images.Add(sized(loaded, (g.UserInput.GetImageWidth(), g.UserInput.GetImageHeight())));
        }
        if (FrameImage(g, T2IParamTypes.VideoEndImage) is Image end)
        {
            // The very same call the video stage makes, so Swarm's node cache hands back the node it already created, which loads the image as-is.
            images.Add(sized(g.LoadImage(end, "${videoendframe}", false).Path, end.GetResolution()));
        }
        return images;
    }

    /// <summary>Gets an image parameter, if set to an actual image: an init video (video-to-video, upscalers, ...) is not a frame the upsampler can look at.</summary>
    static Image FrameImage(WorkflowGenerator g, T2IRegisteredParam<Image> param) => g.UserInput.TryGet(param, out Image image) && image.Type.MetaType == MediaMetaType.Image ? image : null;

    /// <summary>The video duration, for every video generation: lets the prompt upsampler fit the amount of content to the video, and FL2VA/L2VA system prompts align the last frame with its end.
    /// 'Video Frames' in image-to-video mode (a video model is set), 'Text2Video Frames' in text-to-video mode (the model itself is a video model), divided by 'Video FPS'. Null for an image generation, or when 'Video Frames' isn't set in image-to-video mode.</summary>
    static string VideoDurationNote(WorkflowGenerator g)
    {
        bool imageToVideo = g.UserInput.Get(T2IParamTypes.VideoModel, null) is not null;
        if (!imageToVideo && !g.IsVideoModel())
        {
            return null;
        }
        int? frames = null;
        if (imageToVideo)
        {
            frames = g.UserInput.TryGet(T2IParamTypes.VideoFrames, out int videoFrames) ? videoFrames : null;
        }
        else
        {
            // The latent the model generates into holds the actual frame count: 'Text2Video Frames', or the model's own default when it isn't set.
            // Comfy never runs this node, nothing uses it (and in a full generation it's usually the very same node, reused).
            frames = g.EmptyImage(g.UserInput.GetImageWidth(), g.UserInput.GetImageHeight(), 1).Frames;
        }
        if (frames is null)
        {
            return null;
        }
        // The text-to-video FPS also applies the model's own default when 'Video FPS' isn't set.
        int fps = imageToVideo ? g.UserInput.Get(T2IParamTypes.VideoFPS, 24) : g.Text2VideoFPS();
        return $"Video duration: {(frames.Value / (double)fps).ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)} seconds.";
    }

    /// <summary>Line added after the prompt to enhance for a music model, when 'Text2Audio Duration' is set: the upsampler then writes as much song as fits, and its own duration is not used. Null otherwise.</summary>
    static string AudioDurationNote(WorkflowGenerator g)
    {
        if (!g.IsAudioModel() || !g.UserInput.TryGet(T2IParamTypes.Text2AudioDuration, out double seconds))
        {
            return null;
        }
        return $"Audio duration: {seconds.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture)} seconds.";
    }

    /// <summary>A value of the JSON object the prompt upsampler writes for a music model, and the node inputs it goes to.
    /// Free text unless it has a <see cref="Pattern"/> it must fully match, or a <see cref="Range"/> (then it must be a number, clamped to the range). A missing or invalid value is replaced by <see cref="Fallback"/>.</summary>
    public record class MusicField(string Key, string ParamID, (string Node, string Input)[] Targets)
    {
        /// <summary>Regex a valid value fully matches, null for free text or a number.</summary>
        public string Pattern;

        /// <summary>Range a number gets clamped to, null for a text value.</summary>
        public (double Min, double Max)? Range;

        /// <summary>If true, a number is rounded down to an integer.</summary>
        public bool Integer;

        /// <summary>Value used when the upsampler's is missing or invalid: the one Swarm itself would send.</summary>
        public string Fallback;
    }

    /// <summary>What a valid number looks like, as the upsampler writes it.</summary>
    const string NumberPattern = @"\s*\d+(\.\d+)?\s*";

    /// <summary>Feature flag for backends that have every core ComfyUI node the music fields are extracted and checked with (<see cref="MusicNodes"/>).</summary>
    public const string MusicNodesFeature = "pe_music_nodes";

    static readonly string[] MusicNodes = ["JsonExtractString", "RegexMatch", "PrimitiveString", "ComfySwitchNode", "GetItemFromList", "ComfyNumberConvert", "ComfyMathExpression"];

    /// <summary>The JSON values a music model takes, and where each goes. Null for any other model.
    /// The keys are the same for every model ('caption', 'lyrics', 'duration', 'bpm', 'keyscale', 'timesignature', 'language'), each model only reads those it has an input for.
    /// Choice patterns are the values Swarm's own parameters offer, so the 'Enhance' button can set them.</summary>
    static MusicField[] MusicFieldsFor(T2IModelCompatClass compat, T2IParamInput input)
    {
        string style = T2IParamTypes.Text2AudioStyle.Type.ID, prompt = T2IParamTypes.Prompt.Type.ID, duration = T2IParamTypes.Text2AudioDuration.Type.ID;
        if (compat == T2IModelClassSorter.CompatAceStep15)
        {
            const string encode = "TextEncodeAceStepAudio1.5";
            return [
                new("caption", style, [(encode, "tags")]),
                new("lyrics", prompt, [(encode, "lyrics")]),
                new("duration", duration, [(encode, "duration"), ("EmptyAceStep1.5LatentAudio", "seconds")]) { Range = (15, 600), Fallback = "120" },
                new("bpm", T2IParamTypes.Text2AudioBPM.Type.ID, [(encode, "bpm")]) { Range = (10, 300), Integer = true, Fallback = $"{input.Get(T2IParamTypes.Text2AudioBPM, 120)}" },
                new("timesignature", T2IParamTypes.Text2AudioTimeSignature.Type.ID, [(encode, "timesignature")]) { Pattern = "2|3|4|6", Fallback = input.Get(T2IParamTypes.Text2AudioTimeSignature, "4") },
                new("language", T2IParamTypes.Text2AudioLanguage.Type.ID, [(encode, "language")]) { Pattern = "en|ja|zh|es|de|fr|pt|ru|it|nl|pl|tr|vi|cs|fa|id|ko|uk|hu|ar|sv|ro|el", Fallback = input.Get(T2IParamTypes.Text2AudioLanguage, "en") },
                new("keyscale", T2IParamTypes.Text2AudioKeyScale.Type.ID, [(encode, "keyscale")]) { Pattern = "(C|C#|Db|D|D#|Eb|E|F|F#|Gb|G|G#|Ab|A|A#|Bb|B) (major|minor)", Fallback = input.Get(T2IParamTypes.Text2AudioKeyScale, "E minor") }
            ];
        }
        if (compat == T2IModelClassSorter.CompatMiniMaxMusic3)
        {
            // Its empty latent already takes its length from the encoder's 'seconds' output.
            const string encode = "MiniMaxMusic3TextEncode";
            return [
                new("caption", style, [(encode, "caption")]),
                new("lyrics", prompt, [(encode, "lyrics")]),
                new("duration", duration, [(encode, "max_duration")]) { Range = (15, 360), Fallback = "120" }
            ];
        }
        if (compat == T2IModelClassSorter.CompatYue2)
        {
            // Same: its empty latent follows 'YuE2GenerateMusic'.
            const string plan = "YuE2GenerateABC", music = "YuE2GenerateMusic";
            return [
                new("caption", style, [(plan, "style"), (music, "style")]),
                new("lyrics", prompt, [(plan, "lyrics"), (music, "lyrics")]),
                new("duration", duration, [(music, "max_duration")]) { Range = (15, 900), Fallback = "300" }
            ];
        }
        return null;
    }

    /// <summary>Music models: the prompt upsampler writes a JSON object of the model's values (see <see cref="MusicFieldsFor"/>), each extracted and checked in the workflow, then linked to its node inputs.
    /// Only the encode nodes whose lyrics are the global prompt are changed, never a negative one. 'Text2Audio Style' is replaced by the upsampler's caption, and its duration is only used when 'Text2Audio Duration' isn't set.
    /// The whole global prompt is enhanced at once, sections and sub-prompts mean nothing to a music model.</summary>
    static void ApplyMusic(WorkflowGenerator g, MusicField[] fields, string global)
    {
        List<string> ignored = IgnoredTexts.TryGetValue(g.UserInput, out List<string> ignoredTexts) ? ignoredTexts : [];
        string visible = SplitIgnored(global, ignored).Visible;
        HashSet<string> classes = [.. fields.SelectMany(f => f.Targets.Select(t => t.Node))];
        bool isTarget(JObject node) => classes.Contains($"{node["class_type"]}") && node["inputs"] is JObject inputs
            && (!inputs.ContainsKey("lyrics") || (inputs["lyrics"] is JValue { Type: JTokenType.String } lyrics && $"{lyrics}".Trim() == global));
        List<JObject> targets = [.. g.Workflow.Values().OfType<JObject>().Where(isTarget)];
        JObject encoder = targets.FirstOrDefault(n => n["inputs"]["lyrics"] is not null);
        if (visible == "" || encoder is null)
        {
            return;
        }
        if (!g.Features.Contains(MusicNodesFeature))
        {
            throw new SwarmUserErrorException($"Prompt Enhancer: music models need ComfyUI's {MusicNodes.Select(n => $"'{n}'").JoinString(", ")} nodes, update ComfyUI.");
        }
        JArray clip = encoder["inputs"]["clip"] as JArray;
        JArray json = Enhance(g, Prepare(g, clip), visible, "enhanced_prompt", clip);
        SaveMetadata(g, "enhanced_prompt", json);
        // The saved prompt becomes the lyrics the model got (see StoreMusicValue), so the user's own is kept apart, while it's still known for sure.
        g.UserInput.ExtraMeta[PreEnhancementPromptMeta] = g.UserInput.Get(T2IParamTypes.Prompt, "");
        bool userDuration = g.UserInput.TryGet(T2IParamTypes.Text2AudioDuration, out double _);
        foreach (MusicField field in fields)
        {
            if (field.ParamID == T2IParamTypes.Text2AudioDuration.Type.ID && userDuration)
            {
                continue;
            }
            JArray value = MusicValue(g, json, field);
            // Sent back to be checked again and set as the generation's own parameter (see StoreMusicValue), so reusing the parameters gives the values the model got.
            SaveMetadata(g, $"{MusicMetaPrefix}{field.Key}", MusicText(g, json, field));
            foreach (JObject node in targets)
            {
                foreach (string input in field.Targets.Where(t => t.Node == $"{node["class_type"]}").Select(t => t.Input))
                {
                    node["inputs"][input] = value.DeepClone();
                }
            }
        }
        TrackEnhancementTime(g.UserInput, [$"{json[0]}"]);
    }

    /// <summary>Extracts one field from the upsampler's JSON text in the workflow: 'JsonExtractString', then for a checked value 'RegexMatch' picks it or the fallback ('PrimitiveString') through 'ComfySwitchNode'.
    /// A choice then goes through 'GetItemFromList', whose any-type output fits a model's dropdown (combo) input. A number goes through 'ComfyNumberConvert' and gets clamped by 'ComfyMathExpression'.</summary>
    static JArray MusicValue(WorkflowGenerator g, JArray json, MusicField field)
    {
        JArray text = MusicText(g, json, field);
        string pattern = field.Range is null ? field.Pattern : NumberPattern;
        if (pattern is null)
        {
            return text;
        }
        JArray valid = [g.CreateNode("RegexMatch", new JObject()
        {
            ["string"] = text,
            ["regex_pattern"] = $"^(?:{pattern})$",
            ["case_insensitive"] = false,
            ["multiline"] = false,
            ["dotall"] = false
        }), 0];
        // A literal on the switch's inputs would be lost when the workflow is opened in the Comfy tab (they have no widget), a linked one is kept.
        // One per field, never shared with another field that happens to have the same value (eg a BPM and a duration both at 120): the overload without input data skips the generic node reuse.
        JArray fallback = [g.CreateNode("PrimitiveString", (_, node) => node["inputs"] = new JObject() { ["value"] = field.Fallback }), 0];
        JArray value = [g.CreateNode("ComfySwitchNode", new JObject() { ["switch"] = valid, ["on_true"] = text, ["on_false"] = fallback }), 0];
        if (field.Range is not { } range)
        {
            // The Comfy tab types the switch's output as text and refuses to link it to a dropdown (combo) input, but takes 'GetItemFromList's any-type output. The backend takes both.
            return [g.CreateNode("GetItemFromList", new JObject() { ["list"] = value, ["index"] = 0 }), 0];
        }
        JArray number = [g.CreateNode("ComfyNumberConvert", new JObject() { ["value"] = value }), 0];
        string clamp = FormattableString.Invariant($"min(max(a, {range.Min}), {range.Max})");
        // Outputs: FLOAT, INT (rounded down).
        return [g.CreateNode("ComfyMathExpression", new JObject() { ["expression"] = clamp, ["values.a"] = number }), field.Integer ? 1 : 0];
    }

    /// <summary>The field's raw text in the upsampler's JSON, as a workflow output ('' when missing). The same node for every call.</summary>
    static JArray MusicText(WorkflowGenerator g, JArray json, MusicField field) => [g.CreateNode("JsonExtractString", new JObject() { ["json_string"] = json, ["key"] = field.Key }), 0];

    /// <summary>Metadata key prefix of the music fields sent back from the workflow, followed by the field's JSON key.</summary>
    const string MusicMetaPrefix = "pe_music_";

    /// <summary>A value's text in the upsampler's JSON, as 'JsonExtractString' gives it. Null when missing.</summary>
    static string JsonText(JObject json, string key) => json[key] is JValue token && token.Type != JTokenType.Null
        ? (token.Type == JTokenType.String ? $"{token}" : token.ToString(Newtonsoft.Json.Formatting.None)) : null;

    /// <summary>The same check as <see cref="MusicValue"/>, for the 'Enhance' button and the values sent back from the workflow: the checked (and clamped) value, or null when it's missing or invalid.</summary>
    static string CheckedMusicValue(string text, MusicField field)
    {
        if (text is null)
        {
            return null;
        }
        string pattern = field.Range is null ? field.Pattern : NumberPattern;
        if (pattern is not null && !System.Text.RegularExpressions.Regex.IsMatch(text, $"^(?:{pattern})$"))
        {
            return null;
        }
        if (field.Range is not { } range)
        {
            return text;
        }
        double number = Math.Clamp(double.Parse(text.Trim(), System.Globalization.CultureInfo.InvariantCulture), range.Min, range.Max);
        return field.Integer ? $"{(long)number}" : number.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>The first JSON object in the upsampler's text (it may be wrapped in a markdown code block), as ComfyUI's 'JsonExtractString' finds it. Null if there is none.</summary>
    static JObject FirstJsonObject(string text)
    {
        for (int start = text.IndexOf('{'); start >= 0; start = text.IndexOf('{', start + 1))
        {
            try
            {
                return JObject.Load(new Newtonsoft.Json.JsonTextReader(new StringReader(text[start..])));
            }
            catch (Newtonsoft.Json.JsonException)
            {
            }
        }
        return null;
    }

    /// <summary>Creates a 'TextGenerate' node for one prompt, plus the metadata node for its reasoning if thinking is on.
    /// The caller saves the text itself under 'metaKey', once it knows the full text that goes on to the encoder.</summary>
    static JArray Enhance(WorkflowGenerator g, Setup setup, string userPrompt, string metaKey, JArray modelClip)
    {
        JArray clip = setup.Clip;
        if (clip is null)
        {
            clip = modelClip ?? g.CurrentTextEnc.Path;
            // Checked per encoder actually used: a base and a refiner model can have different ones.
            JObject loader = FindClipLoader(g, clip);
            if (loader is null || !loader.Properties().Any(p => IsClipNameInput(p.Name) && IsGeneratorName($"{p.Value}")))
            {
                throw new SwarmUserErrorException("Prompt Enhancer: the selected model's text encoder is not an LLM and cannot generate text. Pick an explicit LLM in '[PE] Prompt Upsampler'.");
            }
        }
        clip = PatchEncoder(g, setup, clip);
        JObject inputs = (JObject)setup.Inputs.DeepClone();
        inputs["clip"] = clip.DeepClone();
        inputs["prompt"] = setup.DurationNote is null ? userPrompt : $"{userPrompt}\n\n{setup.DurationNote}";
        string gen = g.CreateNode(g.Features.Contains(TextGenerateV2Feature) ? "TextGenerateV2" : "TextGenerate", inputs, id: $"{TextProgressKey}:{g.LastID++}", idMandatory: false);
        if (inputs.Value<bool>("thinking"))
        {
            SaveMetadata(g, $"{metaKey}_thinking", new JArray(gen, 1));
        }
        return [gen, 0];
    }

    static void SaveMetadata(WorkflowGenerator g, string key, JToken value)
    {
        g.CreateNode("SwarmAddSaveMetadataWS", new JObject()
        {
            ["key"] = key,
            ["value"] = value
        });
    }
}
