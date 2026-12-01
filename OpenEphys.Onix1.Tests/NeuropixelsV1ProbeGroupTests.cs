using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace OpenEphys.Onix1.Tests
{
    // A probe group's channel mapping comes from the NeuropixelsV1Variant that its probe interface file's
    // model name resolves to.
    public class NeuropixelsV1ProbeGroupTests
    {
        [Fact]
        public void GetChannel_MatchesModuloFormula_ForEveryContact()
        {
            var probeGroup = TestFixtures.StandardNp1();
            for (int i = 0; i < probeGroup.NumberOfContacts; i++)
                Assert.Equal(i % NeuropixelsV1.ChannelCount, probeGroup.GetChannel(i));
        }

        [Theory]
        [InlineData("NP1000")]
        [InlineData("np1000")]
        [InlineData("NP1001")]
        [InlineData("PRB_1_4_0480_1")]
        [InlineData("PRB_1_4_0480_1_C")]
        [InlineData("PRB_1_2_0480_2")]
        public void VariantRegistry_ResolvesEveryNamingAliasToTheSameDescriptor(string partNumber)
        {
            var canonical = NeuropixelsV1VariantRegistry.Resolve("NP1000");
            var resolved = NeuropixelsV1VariantRegistry.Resolve(partNumber);

            Assert.Same(canonical, resolved);
        }

        [Fact]
        public void VariantRegistry_Resolve_ThrowsNotSupportedForUnknownPartNumber()
        {
            Assert.Throws<NotSupportedException>(() => NeuropixelsV1VariantRegistry.Resolve("NOT_A_REAL_PART_NUMBER"));
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        public void VariantRegistry_Resolve_ThrowsArgumentExceptionForNullOrEmpty(string partNumber)
        {
            Assert.Throws<ArgumentException>(() => NeuropixelsV1VariantRegistry.Resolve(partNumber));
        }

        [Fact]
        public void ValidateProbePartNumber_PassesWhenPartNumberMatchesModelName()
        {
            var probeGroup = TestFixtures.StandardNp1();
            NeuropixelsV1Helper.ValidateProbePartNumber(probeGroup.Probe.Annotations.ModelName, probeGroup);
        }

        [Fact]
        public void ValidateProbePartNumber_PassesForOldStyleEepromAlias()
        {
            var probeGroup = TestFixtures.StandardNp1();
            NeuropixelsV1Helper.ValidateProbePartNumber("PRB_1_4_0480_1", probeGroup);
        }

        [Fact]
        public void ValidateProbePartNumber_ThrowsOnMismatchBetweenTwoResolvableFamilies()
        {
            // NP1000 (standard) and NP1100 (UHD Fixed) are both registered but genuinely different
            // probes, and must not be treated as equal.
            var probeGroup = TestFixtures.StandardNp1();
            Assert.Throws<ArgumentException>(() => NeuropixelsV1Helper.ValidateProbePartNumber("NP1100", probeGroup));
        }

        [Fact]
        public void ValidateProbePartNumber_ThrowsNotSupportedForUnresolvableEepromString()
        {
            var probeGroup = TestFixtures.StandardNp1();
            Assert.Throws<NotSupportedException>(() =>
                NeuropixelsV1Helper.ValidateProbePartNumber("GARBAGE_EEPROM_STRING", probeGroup));
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        public void ValidateProbePartNumber_ThrowsWhenEepromReadEmpty(string partNumber)
        {
            var probeGroup = TestFixtures.StandardNp1();
            Assert.Throws<ArgumentException>(() => NeuropixelsV1Helper.ValidateProbePartNumber(partNumber, probeGroup));
        }

        // NHP Active probes use the standard probe's channel = contact % 384 mapping at every shank length,
        // as in neuropixels-pxi's Geometry::NHP2, with more electrodes and banks.
        [Theory]
        [InlineData("NP1010", 960, 3)]
        [InlineData("NP1011", 960, 3)]
        [InlineData("NP1012", 960, 3)]
        [InlineData("NP1013", 960, 3)]
        [InlineData("NP1014", 960, 3)]
        [InlineData("NP1015", 960, 3)]
        [InlineData("NP1016", 960, 3)]
        [InlineData("NP1017", 960, 3)]
        [InlineData("NP1020", 2496, 7)]
        [InlineData("NP1021", 2496, 7)]
        [InlineData("NP1022", 2496, 7)]
        [InlineData("NP1030", 4416, 12)]
        [InlineData("NP1031", 4416, 12)]
        [InlineData("NP1032", 4416, 12)]
        [InlineData("NP1033", 4416, 12)]
        public void VariantRegistry_NhpActive_HasExpectedElectrodeCountAndBankCount(
            string partNumber, int expectedElectrodeCount, int expectedBankCount)
        {
            var variant = NeuropixelsV1VariantRegistry.Resolve(partNumber);
            Assert.Equal(expectedElectrodeCount, variant.ElectrodeCount);
            Assert.Equal(expectedBankCount, variant.BankCount);
        }

        [Theory]
        [InlineData("NP1010", 960)]
        [InlineData("NP1020", 2496)]
        [InlineData("NP1030", 4416)]
        public void VariantRegistry_NhpActive_GetChannel_MatchesModuloFormula_ForEveryContact(
            string partNumber, int electrodeCount)
        {
            var variant = NeuropixelsV1VariantRegistry.Resolve(partNumber);
            for (int i = 0; i < electrodeCount; i++)
                Assert.Equal(i % NeuropixelsV1.ChannelCount, variant.GetChannel(i));
        }

        // Within each electrode count, the staggered (checkerboard) and linear part numbers have the same
        // channel mapping but separate variants, because only the staggered ones support the column and
        // tetrode presets.
        [Fact]
        public void VariantRegistry_NhpActiveGroups_ShareDescriptorWithinSiteLayoutOnly()
        {
            var nhp10Staggered = NeuropixelsV1VariantRegistry.Resolve("NP1010");
            Assert.Same(nhp10Staggered, NeuropixelsV1VariantRegistry.Resolve("NP1011"));
            Assert.Same(nhp10Staggered, NeuropixelsV1VariantRegistry.Resolve("NP1014"));
            Assert.NotSame(nhp10Staggered, NeuropixelsV1VariantRegistry.Resolve("NP1015"));

            var nhp10Other = NeuropixelsV1VariantRegistry.Resolve("NP1015");
            Assert.Same(nhp10Other, NeuropixelsV1VariantRegistry.Resolve("NP1017"));

            var nhp25Staggered = NeuropixelsV1VariantRegistry.Resolve("NP1020");
            Assert.Same(nhp25Staggered, NeuropixelsV1VariantRegistry.Resolve("NP1021"));
            Assert.NotSame(nhp25Staggered, NeuropixelsV1VariantRegistry.Resolve("NP1022"));

            var nhp45Staggered = NeuropixelsV1VariantRegistry.Resolve("NP1030");
            Assert.Same(nhp45Staggered, NeuropixelsV1VariantRegistry.Resolve("NP1031"));
            Assert.NotSame(nhp45Staggered, NeuropixelsV1VariantRegistry.Resolve("NP1033"));

            Assert.NotSame(nhp10Staggered, nhp25Staggered);
            Assert.NotSame(nhp25Staggered, nhp45Staggered);
            Assert.NotSame(nhp10Staggered, nhp45Staggered);
            Assert.NotSame(nhp10Staggered, NeuropixelsV1VariantRegistry.Resolve("NP1000"));
        }

        // UHD Fixed probes have 384 electrodes in one bank, each on the channel of the same number, and no
        // internal reference electrode, as in neuropixels-pxi's Geometry::UHDPassive.
        [Theory]
        [InlineData("NP1100")]
        [InlineData("NP1120")]
        [InlineData("NP1121")]
        [InlineData("NP1122")]
        [InlineData("NP1123")]
        public void VariantRegistry_UhdFixed_HasIdentityFormulaSingleBankNoReferenceElectrode(string partNumber)
        {
            var variant = NeuropixelsV1VariantRegistry.Resolve(partNumber);

            Assert.Equal(NeuropixelsV1.ChannelCount, variant.ElectrodeCount);
            Assert.Equal(1, variant.BankCount);
            Assert.False(variant.HasInternalReferenceElectrode);

            for (int i = 0; i < variant.ElectrodeCount; i++)
                Assert.Equal(i, variant.GetChannel(i));
        }

        [Fact]
        public void VariantRegistry_UhdFixedPartNumbers_ShareTheSameDescriptor()
        {
            var canonical = NeuropixelsV1VariantRegistry.Resolve("NP1100");
            Assert.Same(canonical, NeuropixelsV1VariantRegistry.Resolve("NP1120"));
            Assert.Same(canonical, NeuropixelsV1VariantRegistry.Resolve("NP1121"));
            Assert.Same(canonical, NeuropixelsV1VariantRegistry.Resolve("NP1122"));
            Assert.Same(canonical, NeuropixelsV1VariantRegistry.Resolve("NP1123"));
        }

        // NB: These part numbers are mapped to NP1032, the 45 mm probe with the linear site layout, only
        // because they have the same electrode count. The mapping has not been checked against any source.
        [Theory]
        [InlineData("NP1040")]
        [InlineData("NP1041")]
        [InlineData("NP1042")]
        [InlineData("NP1050")]
        [InlineData("NP1051")]
        public void VariantRegistry_BestGuessNhp45mmSiblings_ShareDescriptorWithNP1032(string partNumber)
        {
            var canonical = NeuropixelsV1VariantRegistry.Resolve("NP1032");
            var resolved = NeuropixelsV1VariantRegistry.Resolve(partNumber);

            Assert.Same(canonical, resolved);
            Assert.Equal(4416, resolved.ElectrodeCount);
            Assert.False(resolved.SupportsColumnAndTetrodePresets);
        }

        [Fact]
        public void Variant_IsInternalReferenceContact_IsGatedByHasInternalReferenceElectrode()
        {
            // UHD Fixed: contact 191 is an ordinary electrode, must never be skipped.
            var uhd = NeuropixelsV1VariantRegistry.Resolve("NP1100");
            Assert.False(uhd.IsInternalReferenceContact(191));
            Assert.False(uhd.IsInternalReferenceContact(0));

            // Standard NP1.0/NHP Active: 191 (mod 384) is always the reference electrode.
            foreach (var partNumber in new[] { "NP1000", "NP1010", "NP1020" })
            {
                var variant = NeuropixelsV1VariantRegistry.Resolve(partNumber);
                Assert.True(variant.IsInternalReferenceContact(191));
                Assert.False(variant.IsInternalReferenceContact(190));
            }
        }

        [Fact]
        public void Variant_SupportsColumnAndTetrodePresets_IsTrueOnlyForStaggeredSiteLayouts()
        {
            Assert.True(NeuropixelsV1VariantRegistry.Resolve("NP1000").SupportsColumnAndTetrodePresets);
            Assert.True(NeuropixelsV1VariantRegistry.Resolve("NP1001").SupportsColumnAndTetrodePresets);

            // NHP Active's staggered (checkerboard) part numbers share standard NP1.0's site layout.
            foreach (var partNumber in new[] { "NP1010", "NP1011", "NP1012", "NP1013", "NP1014", "NP1020", "NP1021", "NP1030", "NP1031" })
                Assert.True(NeuropixelsV1VariantRegistry.Resolve(partNumber).SupportsColumnAndTetrodePresets);

            // The linear part numbers with the same electrode counts, and the UHD probes, do not have the
            // alternating columns that SingleColumn and Tetrodes assume.
            foreach (var partNumber in new[] { "NP1015", "NP1016", "NP1017", "NP1022", "NP1032", "NP1033", "NP1100", "NP1110" })
                Assert.False(NeuropixelsV1VariantRegistry.Resolve(partNumber).SupportsColumnAndTetrodePresets);
        }

        [Fact]
        public void Variant_SupportsLeftRightColumnPresets_IsTrueOnlyForTheFixedTwoColumnNhp45mmSiblings()
        {
            // NB: These probes have two fixed columns, like NP2.0, so a channel's column is set by its
            // parity in every bank.
            foreach (var partNumber in new[] { "NP1032", "NP1033", "NP1040", "NP1041", "NP1042", "NP1050", "NP1051" })
                Assert.True(NeuropixelsV1VariantRegistry.Resolve(partNumber).SupportsLeftRightColumnPresets);

            foreach (var partNumber in new[] { "NP1000", "NP1010", "NP1020", "NP1030", "NP1031", "NP1100", "NP1110" })
                Assert.False(NeuropixelsV1VariantRegistry.Resolve(partNumber).SupportsLeftRightColumnPresets);
        }

        // A probe interface file of unknown variant is deserialized as the abstract NeuropixelsV1ProbeGroup,
        // and NeuropixelsV1ProbeGroupConverter picks the concrete type from the part number in the file.
        [Fact]
        public void ProbeGroupConverter_ResolvesContactProbeGroupForStandardPartNumber()
        {
            var json = TestFixtures.LoadJson("NP1000.json");
            var probeGroup = Newtonsoft.Json.JsonConvert.DeserializeObject<NeuropixelsV1ProbeGroup>(
                json, new NeuropixelsV1ProbeGroupConverter());

            Assert.IsType<NeuropixelsV1ContactProbeGroup>(probeGroup);
        }

        [Fact]
        public void ProbeGroupConverter_ResolvesChannelGroupProbeGroupForNp1110()
        {
            var json = TestFixtures.LoadJson("NP1110.json");
            var probeGroup = Newtonsoft.Json.JsonConvert.DeserializeObject<NeuropixelsV1ProbeGroup>(
                json, new NeuropixelsV1ProbeGroupConverter());

            Assert.IsType<NeuropixelsNP1110ProbeGroup>(probeGroup);
        }

        // JsonHelper.DeserializeString passes the converter for every type, so it must not apply to a
        // concrete type. NB: If it did, deserialization would recurse until a StackOverflowException ends
        // the test process.
        [Fact]
        public void ProbeGroupConverter_DoesNotRecurseWhenPresentButTargetingAConcreteTypeDirectly()
        {
            var json = TestFixtures.LoadJson("NP1000.json");
            var probeGroup = Newtonsoft.Json.JsonConvert.DeserializeObject<NeuropixelsV1ContactProbeGroup>(
                json, new NeuropixelsV1ProbeGroupConverter());

            Assert.NotNull(probeGroup);
        }

        [Fact]
        public void Clone_PreservesRuntimeTypeAndChannelMap()
        {
            NeuropixelsV1ProbeGroup original = TestFixtures.StandardNp1();
            original.SelectBank(1);

            var clone = original.Clone();

            Assert.IsType<NeuropixelsV1ContactProbeGroup>(clone);
            Assert.Equal(
                new SortedDictionary<int, int>(original.ChannelMap.ToDictionary(kvp => kvp.Key, kvp => kvp.Value)),
                new SortedDictionary<int, int>(clone.ChannelMap.ToDictionary(kvp => kvp.Key, kvp => kvp.Value)));
        }

        // NeuropixelsV1HeadstageSurveyRunner calls SelectBank through the abstract type.
        [Fact]
        public void SelectBank_ResolvesThroughAbstractBaseReferenceForBothConcreteTypes()
        {
            NeuropixelsV1ProbeGroup contactProbe = TestFixtures.StandardNp1();
            contactProbe.SelectBank(1);
            // NB: 383, because bank 1's internal reference contact (575) is not mapped to a channel
            Assert.Equal(NeuropixelsV1.ChannelCount - 1, contactProbe.ChannelMap.Count);

            var json = TestFixtures.LoadJson("NP1110.json");
            NeuropixelsV1ProbeGroup channelGroupProbe = Newtonsoft.Json.JsonConvert.DeserializeObject<NeuropixelsV1ProbeGroup>(
                json, new NeuropixelsV1ProbeGroupConverter());
            channelGroupProbe.SelectBank(1);
            Assert.Equal(NeuropixelsV1.ChannelCount, channelGroupProbe.ChannelMap.Count);
        }

        // NeuropixelsV1ImGuiDialog calls GetPresets and SelectPreset through the abstract type.
        [Fact]
        public void SelectPreset_ResolvesThroughAbstractBaseReferenceForBothConcreteTypes()
        {
            NeuropixelsV1ProbeGroup contactProbe = TestFixtures.StandardNp1();
            var contactFull = contactProbe.GetPresets().Single(p => p.DisplayName == "Full");
            contactProbe.SelectPreset(contactFull, offset: 1);

            var viaSelectBank = TestFixtures.StandardNp1();
            viaSelectBank.SelectBank(1);
            Assert.Equal(
                new SortedSet<int>(viaSelectBank.ChannelMap.Values),
                new SortedSet<int>(contactProbe.ChannelMap.Values));

            var json = TestFixtures.LoadJson("NP1110.json");
            NeuropixelsV1ProbeGroup channelGroupProbe = Newtonsoft.Json.JsonConvert.DeserializeObject<NeuropixelsV1ProbeGroup>(
                json, new NeuropixelsV1ProbeGroupConverter());
            var channelGroupFull = channelGroupProbe.GetPresets().Single(p => p.DisplayName == "Full");
            channelGroupProbe.SelectPreset(channelGroupFull, offset: 1);

            var viaSelectBankChannelGroup = Newtonsoft.Json.JsonConvert.DeserializeObject<NeuropixelsV1ProbeGroup>(
                json, new NeuropixelsV1ProbeGroupConverter());
            viaSelectBankChannelGroup.SelectBank(1);
            Assert.Equal(
                new SortedSet<int>(viaSelectBankChannelGroup.ChannelMap.Values),
                new SortedSet<int>(channelGroupProbe.ChannelMap.Values));
        }
    }
}
