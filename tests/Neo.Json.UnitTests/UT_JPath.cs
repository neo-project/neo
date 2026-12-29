// Copyright (C) 2015-2026 The Neo Project.
//
// UT_JPath.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

namespace Neo.Json.UnitTests
{
    [TestClass]
    public class UT_JPath
    {
        private static readonly JObject json = new()
        {
            ["store"] = new JObject
            {
                ["book"] = new JArray
                {
                    new JObject
                    {
                        ["category"] = "reference",
                        ["author"] = "Nigel Rees",
                        ["title"] = "Sayings of the Century",
                        ["price"] = 8.95
                    },
                    new JObject
                    {
                        ["category"] = "fiction",
                        ["author"] = "Evelyn Waugh",
                        ["title"] = "Sword of Honour",
                        ["price"] = 12.99
                    },
                    new JObject
                    {
                        ["category"] = "fiction",
                        ["author"] = "Herman Melville",
                        ["title"] = "Moby Dick",
                        ["isbn"] = "0-553-21311-3",
                        ["price"] = 8.99
                    },
                    new JObject
                    {
                        ["category"] = "fiction",
                        ["author"] = "J. R. R. Tolkien",
                        ["title"] = "The Lord of the Rings",
                        ["isbn"] = "0-395-19395-8",
                        ["price"] = null
                    }
                },
                ["bicycle"] = new JObject
                {
                    ["color"] = "red",
                    ["price"] = 19.95
                }
            },
            ["expensive"] = 10,
            ["data"] = null,
        };

        [TestMethod]
        public void TestOOM()
        {
            var filter = "$" + string.Concat(Enumerable.Repeat("[0" + string.Concat(Enumerable.Repeat(",0", 64)) + "]", 6));
            Assert.ThrowsExactly<InvalidOperationException>(() => _ = JObject.Parse("[[[[[[{}]]]]]]")!.JsonPath(filter));
        }

        [TestMethod]
        public void TestJsonPath()
        {
            Assert.AreEqual(@"[""Nigel Rees"",""Evelyn Waugh"",""Herman Melville"",""J. R. R. Tolkien""]", json.JsonPath("$.store.book[*].author").ToString());
            Assert.AreEqual(@"[""Nigel Rees"",""Evelyn Waugh"",""Herman Melville"",""J. R. R. Tolkien""]", json.JsonPath("$..author").ToString());
            Assert.AreEqual(@"[[{""category"":""reference"",""author"":""Nigel Rees"",""title"":""Sayings of the Century"",""price"":8.95},{""category"":""fiction"",""author"":""Evelyn Waugh"",""title"":""Sword of Honour"",""price"":12.99},{""category"":""fiction"",""author"":""Herman Melville"",""title"":""Moby Dick"",""isbn"":""0-553-21311-3"",""price"":8.99},{""category"":""fiction"",""author"":""J. R. R. Tolkien"",""title"":""The Lord of the Rings"",""isbn"":""0-395-19395-8"",""price"":null}],{""color"":""red"",""price"":19.95}]", json.JsonPath("$.store.*").ToString());
            Assert.AreEqual(@"[19.95,8.95,12.99,8.99,null]", json.JsonPath("$.store..price").ToString());
            Assert.AreEqual(@"[{""category"":""fiction"",""author"":""Herman Melville"",""title"":""Moby Dick"",""isbn"":""0-553-21311-3"",""price"":8.99}]", json.JsonPath("$..book[2]").ToString());
            Assert.AreEqual(@"[{""category"":""fiction"",""author"":""Herman Melville"",""title"":""Moby Dick"",""isbn"":""0-553-21311-3"",""price"":8.99}]", json.JsonPath("$..book[-2]").ToString());
            Assert.AreEqual(@"[{""category"":""reference"",""author"":""Nigel Rees"",""title"":""Sayings of the Century"",""price"":8.95},{""category"":""fiction"",""author"":""Evelyn Waugh"",""title"":""Sword of Honour"",""price"":12.99}]", json.JsonPath("$..book[0,1]").ToString());
            Assert.AreEqual(@"[{""category"":""reference"",""author"":""Nigel Rees"",""title"":""Sayings of the Century"",""price"":8.95},{""category"":""fiction"",""author"":""Evelyn Waugh"",""title"":""Sword of Honour"",""price"":12.99}]", json.JsonPath("$..book[:2]").ToString());
            Assert.AreEqual(@"[{""category"":""fiction"",""author"":""Evelyn Waugh"",""title"":""Sword of Honour"",""price"":12.99}]", json.JsonPath("$..book[1:2]").ToString());
            Assert.AreEqual(@"[{""category"":""fiction"",""author"":""Herman Melville"",""title"":""Moby Dick"",""isbn"":""0-553-21311-3"",""price"":8.99},{""category"":""fiction"",""author"":""J. R. R. Tolkien"",""title"":""The Lord of the Rings"",""isbn"":""0-395-19395-8"",""price"":null}]", json.JsonPath("$..book[-2:]").ToString());
            Assert.AreEqual(@"[{""category"":""fiction"",""author"":""Herman Melville"",""title"":""Moby Dick"",""isbn"":""0-553-21311-3"",""price"":8.99},{""category"":""fiction"",""author"":""J. R. R. Tolkien"",""title"":""The Lord of the Rings"",""isbn"":""0-395-19395-8"",""price"":null}]", json.JsonPath("$..book[2:]").ToString());
            Assert.AreEqual(@"[{""store"":{""book"":[{""category"":""reference"",""author"":""Nigel Rees"",""title"":""Sayings of the Century"",""price"":8.95},{""category"":""fiction"",""author"":""Evelyn Waugh"",""title"":""Sword of Honour"",""price"":12.99},{""category"":""fiction"",""author"":""Herman Melville"",""title"":""Moby Dick"",""isbn"":""0-553-21311-3"",""price"":8.99},{""category"":""fiction"",""author"":""J. R. R. Tolkien"",""title"":""The Lord of the Rings"",""isbn"":""0-395-19395-8"",""price"":null}],""bicycle"":{""color"":""red"",""price"":19.95}},""expensive"":10,""data"":null}]", json.JsonPath("").ToString());
            Assert.AreEqual(@"[{""book"":[{""category"":""reference"",""author"":""Nigel Rees"",""title"":""Sayings of the Century"",""price"":8.95},{""category"":""fiction"",""author"":""Evelyn Waugh"",""title"":""Sword of Honour"",""price"":12.99},{""category"":""fiction"",""author"":""Herman Melville"",""title"":""Moby Dick"",""isbn"":""0-553-21311-3"",""price"":8.99},{""category"":""fiction"",""author"":""J. R. R. Tolkien"",""title"":""The Lord of the Rings"",""isbn"":""0-395-19395-8"",""price"":null}],""bicycle"":{""color"":""red"",""price"":19.95}},10,null]", json.JsonPath("$.*").ToString());
            Assert.AreEqual(@"[]", json.JsonPath("$..invalidfield").ToString());
        }

        [TestMethod]
        public void TestMaxDepth()
        {
            Assert.ThrowsExactly<InvalidOperationException>(() => _ = json.JsonPath("$..book[*].author"));
        }

        [TestMethod]
        public void TestInvalidFormat()
        {
            Assert.ThrowsExactly<FormatException>(() => _ = json.JsonPath("$..*"));
            Assert.ThrowsExactly<FormatException>(() => _ = json.JsonPath("..book"));
            Assert.ThrowsExactly<FormatException>(() => _ = json.JsonPath("$.."));

            // Test with an empty JSON Path
            // Assert.ThrowsException<FormatException>(() => json.JsonPath(""));

            // Test with only special characters
            Assert.ThrowsExactly<FormatException>(() => _ = json.JsonPath("@#$%^&*()"));

            // Test with unmatched brackets
            Assert.ThrowsExactly<FormatException>(() => _ = json.JsonPath("$.store.book["));
            Assert.ThrowsExactly<FormatException>(() => _ = json.JsonPath("$.store.book)]"));

            // Test with invalid operators
            Assert.ThrowsExactly<FormatException>(() => _ = json.JsonPath("$.store.book=>2"));

            // Test with incorrect field syntax
            Assert.ThrowsExactly<FormatException>(() => _ = json.JsonPath("$.store.'book'"));
            Assert.ThrowsExactly<FormatException>(() => _ = json.JsonPath("$.store.[book]"));

            // Test with unexpected end of expression
            Assert.ThrowsExactly<FormatException>(() => _ = json.JsonPath("$.store.book[?(@.price<"));

            // Test with invalid array indexing
            // Assert.ThrowsException<FormatException>(() => json.JsonPath("$.store.book['one']"));
            // Assert.ThrowsException<FormatException>(() => json.JsonPath("$.store.book[999]"));

            // Test with invalid recursive descent
            Assert.ThrowsExactly<FormatException>(() => _ = json.JsonPath("$..*..author"));

            // Test with nonexistent functions
            Assert.ThrowsExactly<FormatException>(() => _ = json.JsonPath("$.store.book.length()"));

            // Test with incorrect use of wildcards
            // Assert.ThrowsException<FormatException>(() => json.JsonPath("$.*.store"));

            // Test with improper use of filters
            Assert.ThrowsExactly<FormatException>(() => _ = json.JsonPath("$.store.book[?(@.price)]"));

            // Test with mixing of valid and invalid syntax
            Assert.ThrowsExactly<FormatException>(() => _ = json.JsonPath("$.store.book[*],$.invalid"));

            // Test with invalid escape sequences
            Assert.ThrowsExactly<FormatException>(() => _ = json.JsonPath("$.store.book[\\]"));

            // Test with incorrect property access
            Assert.ThrowsExactly<FormatException>(() => _ = json.JsonPath("$.store.'b?ook'"));

            // Test with invalid use of wildcard in array index
            // Assert.ThrowsException<FormatException>(() => json.JsonPath("$.store.book[*]"));

            // Test with missing operators in filter expressions
            Assert.ThrowsExactly<FormatException>(() => _ = json.JsonPath("$.store.book[?(@.price)]"));

            // Test with incorrect boolean logic in filters
            Assert.ThrowsExactly<FormatException>(() => _ = json.JsonPath("$.store.book[?(@.price AND @.title)]"));

            // Test with nested filters without proper closure
            Assert.ThrowsExactly<FormatException>(() => _ = json.JsonPath("$.store.book[?(@.price[?(@ < 10)])]"));

            // Test with misplaced recursive descent operator
            // Assert.ThrowsException<FormatException>(() => json.JsonPath("$..store..book"));

            // Test with using JSONPath reserved keywords incorrectly
            Assert.ThrowsExactly<FormatException>(() => _ = json.JsonPath("$..@.book"));

            // Test with incorrect combinations of valid operators
            Assert.ThrowsExactly<FormatException>(() => _ = json.JsonPath("$.store.book..[0]"));

            // Test with invalid script expressions (if supported)
            Assert.ThrowsExactly<FormatException>(() => _ = json.JsonPath("$.store.book[(@.length-1)]"));
        }

        [TestMethod]
        [DoNotParallelize]
        public void TestJsonPathNegativeIndicesInvariantAcrossCultures()
        {
            string[] expressions = ["$..book[-1]", "$..book[-3:-1]", "$..book[-2:]", "$..book[-1,0]"];
            var original = System.Globalization.CultureInfo.CurrentCulture;
            try
            {
                System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.InvariantCulture;
                var expected = expressions.Select(expr => json.JsonPath(expr).ToString()).ToArray();

                foreach (var cultureName in new[] { "ar-SA", "fa-IR", "he-IL", "sv-SE" })
                {
                    System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.GetCultureInfo(cultureName);
                    for (int i = 0; i < expressions.Length; i++)
                    {
                        Assert.AreEqual(expected[i], json.JsonPath(expressions[i]).ToString(),
                            $"Mismatch for {expressions[i]} under {cultureName}");
                    }
                }
            }
            finally
            {
                System.Globalization.CultureInfo.CurrentCulture = original;
            }
        }
    }
}
