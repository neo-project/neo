// Copyright (C) 2015-2026 The Neo Project.
//
// ApplicationEngine.OpCodePricesV1.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Neo.Json;
using Neo.VM;
using Neo.VM.Types;
using System;
using System.Collections.Generic;
using System.IO;

namespace Neo.SmartContract
{
    partial class ApplicationEngine
    {
        public const int OpcodePriceMultiplier = 1000;

        /// <summary>
        /// The name of the embedded resource holding the opcode price coefficients used since Huyao hardfork.
        /// </summary>
        private const string PricesV1ResourceName = "Neo.SmartContract.OpCodePricesV1.json";

        // Opcode price coefficients used since Huyao hardfork: "static" maps opcode names to fixed
        // coefficients, "dynamic" holds the weights of the linear dynamic price formulas.
        private static readonly JObject PricesV1 = LoadPricesV1(typeof(ApplicationEngine).Assembly.GetManifestResourceStream(PricesV1ResourceName));

        // Dynamic fee weights
        private static readonly OpCodePriceWeights AppendW = DynamicWeights("Append");
        private static readonly OpCodePriceWeights AssertW = DynamicWeights("Assert");
        private static readonly OpCodePriceWeights CatW = DynamicWeights("Cat");
        private static readonly OpCodePriceWeights ClearW = DynamicWeights("Clear");
        private static readonly OpCodePriceWeights ClearItemsW = DynamicWeights("ClearItems");
        private static readonly OpCodePriceWeights ConvertAnyW = DynamicWeights("ConvertAny");
        private static readonly OpCodePriceWeights ConvertArrayOrStructW = DynamicWeights("ConvertArrayOrStruct");
        private static readonly OpCodePriceWeights ConvertByteArrayOrBufferW = DynamicWeights("ConvertByteArrayOrBuffer");
        private static readonly OpCodePriceWeights DropW = DynamicWeights("Drop");
        private static readonly OpCodePriceWeights EndFinallyW = DynamicWeights("EndFinally");
        private static readonly OpCodePriceWeights HasKeyW = DynamicWeights("HasKey");
        private static readonly OpCodePriceWeights InitSlotW = DynamicWeights("InitSlot");
        private static readonly OpCodePriceWeights IsNullW = DynamicWeights("IsNull");
        private static readonly OpCodePriceWeights IsTypeW = DynamicWeights("IsType");
        private static readonly OpCodePriceWeights KeysW = DynamicWeights("Keys");
        private static readonly OpCodePriceWeights MemcpyW = DynamicWeights("Memcpy");
        private static readonly OpCodePriceWeights NewArrayAnyW = DynamicWeights("NewArrayAny");
        private static readonly OpCodePriceWeights NewArrayByteOrIntW = DynamicWeights("NewArrayByteOrInt");
        private static readonly OpCodePriceWeights NewBufferW = DynamicWeights("NewBuffer");
        private static readonly OpCodePriceWeights PackW = DynamicWeights("Pack");
        private static readonly OpCodePriceWeights PackMapW = DynamicWeights("PackMap");
        private static readonly OpCodePriceWeights PickItemW = DynamicWeights("PickItem");
        private static readonly OpCodePriceWeights PopItemW = DynamicWeights("PopItem");
        private static readonly OpCodePriceWeights RemoveArrayOrStructW = DynamicWeights("RemoveArrayOrStruct");
        private static readonly OpCodePriceWeights RemoveMapW = DynamicWeights("RemoveMap");
        private static readonly OpCodePriceWeights ReverseItemsArrW = DynamicWeights("ReverseItemsArr");
        private static readonly OpCodePriceWeights ReverseItemsBufW = DynamicWeights("ReverseItemsBuf");
        private static readonly OpCodePriceWeights ReverseW = DynamicWeights("Reverse");
        private static readonly OpCodePriceWeights RollW = DynamicWeights("Roll");
        private static readonly OpCodePriceWeights SetItemW = DynamicWeights("SetItem");
        private static readonly OpCodePriceWeights SizeW = DynamicWeights("Size");
        private static readonly OpCodePriceWeights StW = DynamicWeights("St");
        private static readonly OpCodePriceWeights SubstrW = DynamicWeights("Substr");
        private static readonly OpCodePriceWeights ThrowW = DynamicWeights("Throw");
        private static readonly OpCodePriceWeights UnpackW = DynamicWeights("Unpack");
        private static readonly OpCodePriceWeights ValuesW = DynamicWeights("Values");
        private static readonly OpCodePriceWeights XDropW = DynamicWeights("XDrop");

        internal static readonly long[] StaticCoefficients;

        /// <summary>
        /// The default per-opcode dynamic price calculators. Opcodes without an entry
        /// fall back to <see cref="StaticCoefficients"/>.
        /// </summary>
        protected static readonly DynamicPriceTable DefaultDynamicPriceTable = ComposeDynamicPriceTable();

        /// <summary>
        /// The <see cref="SmartContract.DynamicPriceTable"/> used by this instance to price opcodes since Huyao hardfork.
        /// </summary>
        public DynamicPriceTable DynamicPriceTable { get; }

        private static DynamicPriceTable ComposeDynamicPriceTable()
        {
            return new DynamicPriceTable(new Dictionary<OpCode, DynamicPriceTable.PriceFunc?>
            {
                [OpCode.APPEND] = AppendGas,
                [OpCode.ASSERT] = AssertGas,
                [OpCode.ASSERTMSG] = AssertGas,
                [OpCode.CAT] = CatGas,
                [OpCode.CLEAR] = ClearGas,
                [OpCode.CLEARITEMS] = ClearItemsGas,
                [OpCode.CONVERT] = ConvertGas,
                [OpCode.DROP] = DropGas,
                [OpCode.ENDFINALLY] = EndFinallyGas,
                [OpCode.HASKEY] = HasKeyGas,
                [OpCode.INITSLOT] = InitSlotGas,
                [OpCode.INITSSLOT] = InitSlotGas,
                [OpCode.ISNULL] = IsNullGas,
                [OpCode.ISTYPE] = IsTypeGas,
                [OpCode.KEYS] = KeysGas,
                [OpCode.LEFT] = SubstrGas,
                [OpCode.MEMCPY] = MemcpyGas,
                [OpCode.NEWARRAY] = NewArrayGas,
                [OpCode.NEWARRAY_T] = NewArrayGas,
                [OpCode.NEWBUFFER] = NewBufferGas,
                [OpCode.NEWSTRUCT] = NewArrayGas,
                [OpCode.NIP] = DropGas,
                [OpCode.PACK] = PackGas,
                [OpCode.PACKMAP] = PackMapGas,
                [OpCode.PACKSTRUCT] = PackGas,
                [OpCode.PICKITEM] = PickItemGas,
                [OpCode.POPITEM] = PopItemGas,
                [OpCode.REMOVE] = RemoveGas,
                [OpCode.REVERSEITEMS] = ReverseItemsGas,
                [OpCode.REVERSE3] = ReverseGas,
                [OpCode.REVERSE4] = ReverseGas,
                [OpCode.REVERSEN] = ReverseGas,
                [OpCode.RIGHT] = SubstrGas,
                [OpCode.ROLL] = RollGas,
                [OpCode.ROT] = RollGas,
                [OpCode.SETITEM] = SetItemGas,
                [OpCode.SIZE] = SizeGas,
                [OpCode.STSFLD0] = StGas,
                [OpCode.STSFLD1] = StGas,
                [OpCode.STSFLD2] = StGas,
                [OpCode.STSFLD3] = StGas,
                [OpCode.STSFLD4] = StGas,
                [OpCode.STSFLD5] = StGas,
                [OpCode.STSFLD6] = StGas,
                [OpCode.STSFLD] = StGas,
                [OpCode.STLOC0] = StGas,
                [OpCode.STLOC1] = StGas,
                [OpCode.STLOC2] = StGas,
                [OpCode.STLOC3] = StGas,
                [OpCode.STLOC4] = StGas,
                [OpCode.STLOC5] = StGas,
                [OpCode.STLOC6] = StGas,
                [OpCode.STLOC] = StGas,
                [OpCode.STARG0] = StGas,
                [OpCode.STARG1] = StGas,
                [OpCode.STARG2] = StGas,
                [OpCode.STARG3] = StGas,
                [OpCode.STARG4] = StGas,
                [OpCode.STARG5] = StGas,
                [OpCode.STARG6] = StGas,
                [OpCode.STARG] = StGas,
                [OpCode.SUBSTR] = SubstrGas,
                [OpCode.THROW] = ThrowGas,
                [OpCode.UNPACK] = UnpackGas,
                [OpCode.VALUES] = ValuesGas,
                [OpCode.XDROP] = XDropGas,
            });
        }

        /// <summary>
        /// Parses opcode price coefficients in the format of the embedded OpCodePricesV1.json.
        /// </summary>
        /// <param name="stream">The JSON data, or <see langword="null"/> if the resource is missing.</param>
        /// <returns>The parsed JSON object.</returns>
        internal static JObject LoadPricesV1(Stream? stream)
        {
            if (stream is null)
                throw new InvalidOperationException($"Missing embedded resource {PricesV1ResourceName}.");
            using (stream)
            {
                var buffer = new byte[stream.Length];
                stream.ReadExactly(buffer);
                return (JObject)JToken.Parse(buffer)!;
            }
        }

        private static OpCodePriceWeights DynamicWeights(string name) => ParseDynamicWeights(PricesV1, name);

        /// <summary>
        /// Reads the weights of the dynamic price formula <paramref name="name"/> from the "dynamic" section.
        /// </summary>
        internal static OpCodePriceWeights ParseDynamicWeights(JObject prices, string name)
        {
            if (prices["dynamic"]?[name] is not JObject weights)
                throw new FormatException($"Missing dynamic price weights {name}.");
            foreach (var key in weights.Properties.Keys)
            {
                if (key is not ("refsDelta" or "length" or "nClonedItems" or "base"))
                    throw new FormatException($"Unknown term {key} in dynamic price weights {name}.");
            }
            if (weights["base"] is not JToken baseWeight)
                throw new FormatException($"Missing base in dynamic price weights {name}.");
            return new OpCodePriceWeights(
                weights["refsDelta"]?.GetInt32() ?? 0,
                weights["length"]?.GetInt32() ?? 0,
                weights["nClonedItems"]?.GetInt32() ?? 0,
                baseWeight.GetInt32());
        }

        /// <summary>
        /// Reads the fixed opcode coefficients from the "static" section; opcodes not listed get 0.
        /// </summary>
        internal static long[] ParseStaticCoefficients(JObject prices)
        {
            if (prices["static"] is not JObject coefficients)
                throw new FormatException("Missing static opcode prices.");
            var result = new long[256];
            foreach (var (name, value) in coefficients.Properties)
            {
                if (!Enum.TryParse(name, out OpCode opcode) || opcode.ToString() != name)
                    throw new FormatException($"Unknown opcode {name} in static opcode prices.");
                result[(byte)opcode] = value!.GetInt32();
            }
            return result;
        }

        /// <summary>
        /// Gets the price for an opcode since Huyao hardfork, using this instance's <see cref="DynamicPriceTable"/>.
        /// </summary>
        /// <param name="baseFee">The base execution fee, in the unit of picoGAS.</param>
        /// <param name="opcode">The opcode.</param>
        /// <param name="param">The price parameters.</param>
        /// <returns>The price in femtoGAS.</returns>
        public long OpcodeV1(long baseFee, OpCode opcode, RunStats param) =>
            checked((long)GetOpcodeV1Price(baseFee, opcode, param));

        internal ulong GetOpcodeV1Price(long baseFee, OpCode opcode, RunStats param)
        {
            var calculator = DynamicPriceTable[opcode];
            long price = calculator is not null ? calculator(param) : StaticCoefficients[(byte)opcode];

            long total = baseFee * price;
            if (total < 0) ThrowNegativeFee();
            return (ulong)total;
        }

        private static long AppendGas(RunStats args) => AppendW.Evaluate(args);
        private static long AssertGas(RunStats args) => AssertW.Evaluate(args);
        private static long CatGas(RunStats args) => CatW.Evaluate(args);
        private static long ClearGas(RunStats args) => ClearW.Evaluate(args);
        private static long ClearItemsGas(RunStats args) => ClearItemsW.Evaluate(args);
        private static long ConvertGas(RunStats args) => args.Type switch
        {
            StackItemType.Any => ConvertAnyW.Evaluate(args),
            StackItemType.Array => ConvertArrayOrStructW.Evaluate(args),
            StackItemType.ByteString => ConvertByteArrayOrBufferW.Evaluate(args),
            _ => throw new InvalidOperationException($"Unsupported type {args.Type} for {OpCode.CONVERT} dynamic pricing."),
        };
        private static long DropGas(RunStats args) => DropW.Evaluate(args);
        private static long EndFinallyGas(RunStats args) => EndFinallyW.Evaluate(args);
        private static long HasKeyGas(RunStats args) => HasKeyW.Evaluate(args);
        private static long InitSlotGas(RunStats args) => InitSlotW.Evaluate(args);
        private static long IsNullGas(RunStats args) => IsNullW.Evaluate(args);
        private static long IsTypeGas(RunStats args) => IsTypeW.Evaluate(args);
        private static long KeysGas(RunStats args) => KeysW.Evaluate(args);
        private static long MemcpyGas(RunStats args) => MemcpyW.Evaluate(args);
        private static long NewArrayGas(RunStats args) => (args.Type == StackItemType.ByteString || args.Type == StackItemType.Integer) ? NewArrayByteOrIntW.Evaluate(args) : NewArrayAnyW.Evaluate(args);
        private static long NewBufferGas(RunStats args) => NewBufferW.Evaluate(args);
        private static long PackGas(RunStats args) => PackW.Evaluate(args);
        private static long PackMapGas(RunStats args) => PackMapW.Evaluate(args);
        private static long PickItemGas(RunStats args) => PickItemW.Evaluate(args);
        private static long PopItemGas(RunStats args) => PopItemW.Evaluate(args);
        private static long RemoveGas(RunStats args) => args.Type == StackItemType.Map ? RemoveMapW.Evaluate(args) : RemoveArrayOrStructW.Evaluate(args);
        private static long ReverseItemsGas(RunStats args) => args.Type == StackItemType.Buffer ? ReverseItemsBufW.Evaluate(args) : ReverseItemsArrW.Evaluate(args);
        private static long ReverseGas(RunStats args) => ReverseW.Evaluate(args);
        private static long RollGas(RunStats args) => RollW.Evaluate(args);
        private static long SetItemGas(RunStats args) => SetItemW.Evaluate(args);
        private static long SizeGas(RunStats args) => SizeW.Evaluate(args);
        private static long StGas(RunStats args) => StW.Evaluate(args);
        private static long SubstrGas(RunStats args) => SubstrW.Evaluate(args);
        private static long ThrowGas(RunStats args) => ThrowW.Evaluate(args);
        private static long UnpackGas(RunStats args) => UnpackW.Evaluate(args);
        private static long ValuesGas(RunStats args) => ValuesW.Evaluate(args);
        private static long XDropGas(RunStats args) => XDropW.Evaluate(args);
    }
}
