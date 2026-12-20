// Copyright (c) Pond Hawk Technologies Inc. All rights reserved.

namespace Pondhawk.Phone.Blazor.Tests;

/// <summary>Numbers as people write them become numbers the PBX accepts.</summary>
public sealed class PhoneNumberTests
{
    [Theory]
    [InlineData("(813) 555-0100", "8135550100")]
    [InlineData("+1 813.555.0100", "18135550100")]
    [InlineData("tel:+1-813-555-0100;ext=5", "18135550100")]
    [InlineData("813-555-0100 x 12", "8135550100")]
    [InlineData("+44 20 7946 0000", "+442079460000")]
    [InlineData("*43", "*43")]
    [InlineData("933", "933")]
    [InlineData("sip:110@example.test", "sip:110@example.test")]
    [InlineData("call me", "")]
    [InlineData("+", "")]
    [InlineData(null, "")]
    public void A_number_is_dialled_without_its_punctuation(string? written, string dialled) =>
        PhoneNumber.ToDial(written).ShouldBe(dialled);

    [Theory]
    [InlineData("8135550100", "(813) 555-0100")]
    [InlineData("+18135550100", "(813) 555-0100")]
    [InlineData("110", "110")]
    [InlineData("+442079460000", "+442079460000")]
    [InlineData("anonymous", "anonymous")]
    public void A_north_american_number_is_shown_the_usual_way(string number, string shown) =>
        PhoneNumber.ToDisplay(number).ShouldBe(shown);
}
