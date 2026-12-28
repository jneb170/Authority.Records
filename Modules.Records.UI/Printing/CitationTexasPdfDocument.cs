using Modules.Records.Domain.Common.Violations;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace Modules.Records.UI.Printing;

/// <summary>
/// Renders the Texas Uniform Traffic Ticket and Complaint (TX17-4R / UTC) form as a fixed-layout PDF
/// from a fully-resolved <see cref="CitationTexasPrintModel"/>. This replaces the former
/// browser-rendered HTML print page, so the output no longer depends on the officer's browser margin
/// or scale settings. The document is pure layout — all data resolution and formatting happens in
/// <see cref="CitationTexasPrintModelBuilder"/>.
///
/// The layout is a faithful (human-eye, not pixel-exact) reproduction of the State master form: the
/// defendant block packs onto the same lines with the same stacked sub-labels, and the offense box is
/// flanked by the same rotated vertical margin fields (ACCIDENT CASE / Leading Causes of Accidents and
/// Conditions that Increased Seriousness of Violation on the left; Arrest-Delivered to, Accepted
/// Bond-Amt. or Type, Receipt No., NAME, Occupation, Social Security Number on the right).
/// <para>
/// Issue #124: a citation that is not issued, or lacks an element a valid citation must carry, prints
/// with a "DRAFT — NOT VALID" watermark and a banner naming what is missing. The offense text is never
/// cut off: it wraps, shrinks in two steps, and past that moves to a continuation sheet. The "Sec." blank
/// is treated the same way (<see cref="SectionLayout"/>), because several linked charges' statutes can
/// fill it when the officer left the section blank. The forms
/// vendor's imprint and stock number that the State master carries are not reproduced.
/// </para>
/// </summary>
public sealed class CitationTexasPdfDocument : IDocument
{
    // The State form face is Arial/Helvetica. We cannot use the system "Arial" because Linux App Service
    // has no Arial and silently falls back to a wider font whose metrics overflow this dense layout and
    // throw (see project_citation_pdf_linux_font). So we bundle Arimo — metric-identical to Arial,
    // freely licensed (OFL) — embedded in this assembly and registered in the static constructor below,
    // so it matches the State face AND renders identically on Windows and Linux.
    private const string FontFamily = "Arimo";

    static CitationTexasPdfDocument()
    {
        // Register the embedded Arimo faces with QuestPDF before any render. Runs in both the web host
        // and the test host (the type is touched before GeneratePdf), so neither relies on a system font.
        var assembly = typeof(CitationTexasPdfDocument).Assembly;
        foreach (var resource in assembly.GetManifestResourceNames())
        {
            if (!resource.EndsWith(".ttf", StringComparison.OrdinalIgnoreCase) ||
                !resource.Contains("Arimo", StringComparison.OrdinalIgnoreCase))
                continue;

            using var stream = assembly.GetManifestResourceStream(resource);
            if (stream is not null)
                QuestPDF.Drawing.FontManager.RegisterFont(stream);
        }
    }

    private const float LabelSize = 5.4f;
    private const float FillSize = 6.6f;
    private const float BodySize = 5.9f;
    private const float CheckSize = 5.6f;
    private const float GridCheckSize = 4.9f;
    private const float SubLabelSize = 4.4f;
    private const float VLabelSize = 5f;
    private const float LineThickness = 0.7f;

    // The form content is always rendered into a fixed-width block so the two page sizes are spaced
    // identically. 4.00in page − 2 × 0.18in margin = 3.64in usable; this is essentially the State form's
    // true width, so it reproduces 1:1 on a 4in thermal roll. The Letter variant pins the same 3.64in
    // block on the left and leaves the rest of the page blank for the future back-of-ticket print.
    private const float FormWidthInches = 3.64f;
    private const float MarginInches = 0.18f;

    private readonly CitationTexasPrintModel _model;
    private readonly CitationPrintSize _size;
    private readonly SectionLayout _section;

    public CitationTexasPdfDocument(CitationTexasPrintModel model, CitationPrintSize size = CitationPrintSize.Letter)
    {
        _model = model;
        _size = size;
        _section = SectionLayout.For(model.ViolationSection);
    }

    public DocumentMetadata GetMetadata() => new() { Title = _model.DocumentTitle };

    public void Compose(IDocumentContainer container)
    {
        var offense = OffenseLayout.For(_model.OtherViolations);

        container.Page(page =>
        {
            SetUpPage(page);

            if (_size == CitationPrintSize.FourInch)
            {
                // Patrol-car thermal printer: a single 4in-wide page with unbounded height (no page
                // breaks), so the whole ticket prints as one continuous strip.
                page.Content().Column(strip =>
                {
                    strip.Item().Element(c => ComposeForm(c, offense));
                    if (_model.HasNotices)
                        strip.Item().PaddingTop(4).Element(ComposeNotices);
                });
            }
            else
            {
                // Letter: the SAME fixed-width form block anchored left; the empty RelativeItem is the
                // blank right half reserved for printing the back of the ticket on the same page later.
                // AutoItem (not RelativeItem) so the form keeps its pinned width and cannot stretch.
                page.Content().Row(row =>
                {
                    row.AutoItem().Element(c => ComposeForm(c, offense));
                    // The notices to the defendant print in the right half, where the back of the ticket goes.
                    if (_model.HasNotices)
                        row.RelativeItem().PaddingLeft(12).AlignTop().Element(ComposeNotices);
                    else
                        row.RelativeItem();
                });
            }
        });

        if (offense.NeedsContinuation || _section.NeedsContinuation)
        {
            container.Page(page =>
            {
                SetUpPage(page);
                page.Content().Element(c => ComposeContinuation(c, offense));
            });
        }
    }

    private void SetUpPage(PageDescriptor page)
    {
        page.Margin(MarginInches, Unit.Inch);
        page.DefaultTextStyle(t => t.FontSize(FillSize).FontColor(Colors.Black).FontFamily(FontFamily));

        if (_size == CitationPrintSize.FourInch)
            page.ContinuousSize(4f, Unit.Inch);
        else
            page.Size(PageSizes.Letter);
    }

    /// <summary>
    /// Builds the form into a fixed-width block. Rendered identically for both page sizes — the only
    /// difference between 4-inch and Letter output is the page wrapper around this block.
    /// </summary>
    private void ComposeForm(IContainer container, OffenseLayout offense)
    {
        container.Width(FormWidthInches, Unit.Inch).Layers(layers =>
        {
            layers.PrimaryLayer().Element(c => ComposeFormBody(c, offense));
            if (_model.IsDraft)
                layers.Layer().Element(DraftWatermark);
        });
    }

    private void ComposeFormBody(IContainer container, OffenseLayout offense)
    {
        container.Border(0.8f).Padding(4).Column(root =>
        {
            root.Spacing(2);

            if (_model.IsDraft)
                ComposeDraftBanner(root);
            ComposeHeader(root);
            ComposeAffidavitIntro(root);
            ComposeTimeRow(root);
            ComposeDefendant(root);
            ComposeVehicle(root);
            ComposeOffenseLocation(root);
            ComposeOffenseBox(root, offense);
            ComposeParking(root);
            ComposeConditionsBox(root);
            ComposeAreaAndHighway(root);
            ComposeFooter(root);
        });
    }

    // ---- Header -----------------------------------------------------------------------------

    private void ComposeHeader(ColumnDescriptor col)
    {
        // The State master carries its forms printer's imprint and stock number here. A generated
        // citation is not that vendor's form, so neither is printed (issue #124).
        col.Item().AlignLeft().Text("Authority Records").FontSize(5.5f);

        col.Item().LineHorizontal(0.5f).LineColor(Colors.Grey.Darken1);

        col.Item().AlignCenter().Text("UNIFORM TRAFFIC TICKET AND COMPLAINT")
            .FontSize(9.5f).Bold().LetterSpacing(0.01f);

        col.Item().Row(row =>
        {
            row.Spacing(6);
            row.RelativeItem(2.2f).Element(c => Field(c, "CASE NO.", _model.CaseNo));
            row.RelativeItem(1.5f).Element(c => Field(c, "DOCKET NO.", _model.DocketNo));
            row.RelativeItem(0.9f).Element(c => Field(c, "PAGE NO.", _model.PageNo));
        });

        col.Item().Row(row =>
        {
            row.RelativeItem().AlignLeft().Text("IN THE NAME AND BY THE AUTHORITY OF THE STATE OF TEXAS").FontSize(BodySize);
        });

        col.Item().AlignRight().Text("COMPLAINT - AFFIDAVIT").FontSize(8.8f).Bold();
    }

    private void ComposeAffidavitIntro(ColumnDescriptor col)
    {
        col.Item().Text(text =>
        {
            text.DefaultTextStyle(t => t.FontSize(BodySize));
            text.Span("IN THE ");
            text.Span(Blank(_model.AffidavitCourtName)).Underline();
            text.Span(" COURT OF ");
            text.Span(Blank(_model.AffidavitCourtOf)).Underline();
        });

        col.Item().Text("THE UNDERSIGNED, BEING DULY SWORN, UPON HIS OATH DEPOSES AND SAYS:")
            .FontSize(BodySize);
    }

    private void ComposeTimeRow(ColumnDescriptor col)
    {
        col.Item().Row(row =>
        {
            row.Spacing(6);
            // DAY OF gets the most room: "September 2026" was cut off as "October …" (issue #98).
            row.RelativeItem(1.15f).Element(c => Field(c, "ON", _model.IssueDate));
            row.RelativeItem(0.5f).Element(c => Field(c, "THE", _model.IssueDayOfMonth));
            row.RelativeItem(1.75f).Element(c => Field(c, "DAY OF", _model.IssueMonthYear));
            row.RelativeItem(0.7f).Element(c => Field(c, "AT", _model.IssueTime));
            row.AutoItem().AlignBottom().PaddingLeft(2).Text(_model.IssueAmPm).FontSize(6);
        });
    }

    private void ComposeDefendant(ColumnDescriptor col)
    {
        // NAME: a single underline carrying LAST / FIRST / INITIAL, with the State form's sub-labels
        // printed BENEATH the line at the matching positions (not as inline field labels).
        col.Item().Column(name =>
        {
            name.Item().Row(row =>
            {
                row.AutoItem().PaddingRight(2).AlignBottom().Text("NAME").FontSize(LabelSize);
                row.RelativeItem().BorderBottom(LineThickness).MinHeight(9).PaddingHorizontal(1).PaddingBottom(1)
                    .AlignBottom().Row(fill =>
                    {
                        fill.RelativeItem(3).Element(c => Fill(c, _model.LastName));
                        fill.RelativeItem(3).Element(c => Fill(c, _model.FirstName));
                        fill.RelativeItem(1).Element(c => Fill(c, _model.Initial));
                    });
            });

            // Sub-labels beneath the line. The left third carries both LAST and (PLEASE PRINT).
            name.Item().PaddingLeft(20).Row(sub =>
            {
                sub.RelativeItem(3).Row(left =>
                {
                    left.RelativeItem().AlignLeft().Text("LAST").FontSize(SubLabelSize);
                    left.RelativeItem().AlignCenter().Text("(PLEASE PRINT)").FontSize(SubLabelSize);
                });
                sub.RelativeItem(3).AlignLeft().Text("FIRST").FontSize(SubLabelSize);
                sub.RelativeItem(1).AlignLeft().Text("INITIAL").FontSize(SubLabelSize);
            });
        });

        col.Item().Element(c => Field(c, "STREET", _model.AddressStreet));
        col.Item().Element(c => Field(c, "CITY - STATE", _model.CityState));

        // AGE / BIRTH DATE / RACE / SEX / HT. / WT. on ONE line, matching the master. BIRTH DATE uses a
        // two-line stacked label (BIRTH over DATE) sitting left of its fill. RACE is wider than the master's so its
        // longest printed category ("Am Ind/AK", CitationRaceOrEthnicity.PrintedForm) fits; AGE, HT. and WT. hold at
        // most three digits and gave it the room.
        col.Item().Row(row =>
        {
            row.Spacing(4);
            row.RelativeItem(0.85f).Element(c => Field(c, "AGE", _model.Age));
            row.RelativeItem(1.7f).Element(c => StackedLabelField(c, "BIRTH", "DATE", _model.BirthDate));
            row.RelativeItem(1.6f).Element(c => Field(c, "RACE", _model.Race));
            row.RelativeItem(1.2f).Element(c => Field(c, "SEX", _model.Sex));
            row.RelativeItem(0.7f).Element(c => Field(c, "HT.", _model.Height));
            row.RelativeItem(0.85f).Element(c => Field(c, "WT.", _model.Weight));
        });

        // DRIV. / LIC. No. stacked label; STATE and KIND are sub-labels under the same continuing line,
        // and DID UNLAWFULLY OPERATE (PARK) trails at the right of that line.
        col.Item().Row(row =>
        {
            row.Spacing(3);
            row.AutoItem().AlignBottom().Column(lbl =>
            {
                lbl.Item().Text("DRIV.").FontSize(LabelSize);
                lbl.Item().Text("LIC. No.").FontSize(LabelSize);
            });
            row.RelativeItem(1.6f).Element(c => SubLabelledFill(c, _model.DriversLicenseNumber, "STATE", _model.DriversLicenseState, "KIND", string.Empty));
            row.AutoItem().AlignBottom().PaddingLeft(2).Text("DID UNLAWFULLY OPERATE (PARK)").FontSize(LabelSize);
        });

        // COMMERCIAL VEHICLE and HAZARDOUS MATERIAL: label first, then the checkbox (master order).
        col.Item().Row(row =>
        {
            row.Spacing(10);
            row.AutoItem().Element(c => CheckAfter(c, _model.VehicleIsCommercial, "COMMERCIAL VEHICLE"));
            row.AutoItem().Element(c => CheckAfter(c, _model.VehicleCarriesHazmat, "HAZARDOUS MATERIAL"));
        });
    }

    private void ComposeVehicle(ColumnDescriptor col)
    {
        col.Item().Row(row =>
        {
            row.Spacing(4);
            row.RelativeItem(2.0f).Element(c => Field(c, "VEH. LIC. No.", _model.PlateNumber));
            row.RelativeItem(0.8f).Element(c => Field(c, "YR.", _model.PlateYear));
            row.RelativeItem(1.0f).Element(c => Field(c, "STATE", _model.PlateState));
        });

        col.Item().Row(row =>
        {
            row.Spacing(4);
            row.RelativeItem(0.8f).Element(c => Field(c, "YR.", _model.ModelYear));
            row.RelativeItem(1.3f).Element(c => Field(c, "MAKE", _model.Make));
            row.RelativeItem(1.1f).Element(c => Field(c, "STYLE", _model.Style));
            row.RelativeItem(1.0f).Element(c => Field(c, "COLOR", _model.Color));
        });
    }

    private void ComposeOffenseLocation(ColumnDescriptor col)
    {
        col.Item().Text(text =>
        {
            text.DefaultTextStyle(t => t.FontSize(BodySize));
            text.Span("UPON A PUBLIC STREET OR HIGHWAY, NAMELY ");
            text.Span(_model.OccurredAt).Underline();
            text.Span(" LOCATED IN THE CITY, VILLAGE, TOWNSHIP, COUNTY AND STATE AFORESAID AND DID THEN AND THERE COMMIT THE FOLLOWING OFFENSE.");
        });
    }

    // ---- Offense box (flanked by vertical margin fields) ------------------------------------

    private void ComposeOffenseBox(ColumnDescriptor col, OffenseLayout offense)
    {
        // The main offense box is flanked the way the master form is: ACCIDENT CASE / Leading Causes of
        // Accidents reads up the left edge; the right edge carries the Arrest-Delivered to / Accepted
        // Bond / Receipt No. / NAME / Occupation / Social Security Number vertical fields.
        col.Item().Row(row =>
        {
            row.ConstantItem(20).Element(c => LeftAccidentStrip(c));
            row.RelativeItem().Border(0.7f).Padding(3).Column(panel => ComposeOffensePanel(panel, offense));
            row.ConstantItem(58).Element(c => RightMarginStrip(c));
        });
    }

    private void LeftAccidentStrip(IContainer container)
    {
        container.Row(strip =>
        {
            strip.ConstantItem(10).BorderLeft(LineThickness).AlignBottom().PaddingBottom(1)
                .RotateLeft().Row(r =>
                {
                    r.AutoItem().Text("ACCIDENT CASE").FontSize(VLabelSize).Bold();
                    r.AutoItem().PaddingLeft(2).Element(c => Box(c, false));
                });
            strip.ConstantItem(9).AlignBottom().RotateLeft().Text("Leading Causes of Accidents").FontSize(VLabelSize - 0.5f);
        });
    }

    private void RightMarginStrip(IContainer container)
    {
        // Reads (left→right in the right margin): the upper Arrest/Bond/Receipt inner column, then the
        // tall NAME / Occupation / Social Security Number lines down the far edge.
        container.Row(strip =>
        {
            VField(strip.ConstantItem(9), "Arrest-Delivered to", string.Empty, withBox: true);
            VField(strip.ConstantItem(9), "Accepted Bond-Amt. or Type", _model.AcceptedBondNotes);
            VField(strip.ConstantItem(9), "Receipt No.", _model.ReceiptNumber);
            VField(strip.ConstantItem(10), "NAME", _model.FullName);
            VField(strip.ConstantItem(10), "Occupation", string.Empty);
            VField(strip.ConstantItem(11), "Social Security Number", _model.SocialSecurityNumber);
        });
    }

    /// <summary>A rotated (bottom-to-top) margin field: a vertical line with its label at the base, and
    /// the value written up the line above the label.</summary>
    private static void VField(IContainer container, string label, string value, bool withBox = false)
    {
        container.BorderLeft(LineThickness).PaddingHorizontal(1).AlignBottom().RotateLeft().Row(r =>
        {
            if (withBox)
                r.AutoItem().PaddingRight(2).AlignMiddle().Element(c => Box(c, false));
            r.AutoItem().Text(label).FontSize(VLabelSize);
            if (!string.IsNullOrEmpty(value))
                r.AutoItem().PaddingLeft(3).Text(value).FontSize(VLabelSize);
        });
    }

    private void ComposeOffensePanel(ColumnDescriptor panel, OffenseLayout offense)
    {
        panel.Spacing(2);

        panel.Item().Row(row =>
        {
            row.AutoItem().AlignBottom().Text("SPEEDING").FontSize(6.2f).Bold();
            row.RelativeItem().PaddingLeft(4).AlignBottom().Text("(over limit)").FontSize(5.2f);
        });

        panel.Item().Row(row =>
        {
            row.Spacing(4);
            row.RelativeItem().Element(c => Check(c, _model.SpeedRange5To10, "5-10 m.p.h."));
            row.RelativeItem().Element(c => Check(c, _model.SpeedRange11To15, "11-15 m.p.h."));
            row.RelativeItem().Element(c => Check(c, _model.SpeedRangeOver15, "over 15 m.p.h."));
        });

        panel.Item().Row(row =>
        {
            row.Spacing(6);
            row.RelativeItem().Element(c => Field(c, "MPH", _model.SpeedMph));
            row.RelativeItem(1.6f).Element(c => Field(c, "in ____ MPH zone", _model.ZoneMph));
        });

        // Four-column checkbox grid (mirrors the printed form's panels 1:1). The first column holds the
        // longest captions, so it is wider; captions use GridCheck's smaller type so words don't break
        // mid-word ("Unreasona / ble") and boxes line up with the first line of their caption (issue #98).
        panel.Item().Row(row =>
        {
            row.Spacing(3);

            row.RelativeItem(1.3f).Column(c =>
            {
                GridCheck(c.Item(), _model.Flag(ViolationFlagKey.UnreasonableForConditions), "Unreasonable for conditions");
                GridCheck(c.Item(), _model.Flag(ViolationFlagKey.UnableToStop), "Unable to stop in assured clear distance ahead");
                GridCheck(c.Item(), _model.Flag(ViolationFlagKey.ImproperLeftTurn), "Improper LEFT TURN");
                GridCheck(c.Item(), _model.Flag(ViolationFlagKey.ImproperRightTurn), "Improper RIGHT TURN");
                GridCheck(c.Item(), _model.Flag(ViolationFlagKey.ImproperPassingAndLaneUsage), "Improper PASSING AND LANE USAGE");
            });

            row.RelativeItem(0.95f).Column(c =>
            {
                GridCheck(c.Item(), _model.Flag(ViolationFlagKey.NoSignal), "No Signal");
                GridCheck(c.Item(), _model.Flag(ViolationFlagKey.SignalDeviceDisobeyed), "Signal device disobeyed");
                GridCheck(c.Item(), _model.Flag(ViolationFlagKey.WrongPlace), "Wrong place");
                GridCheck(c.Item(), _model.Flag(ViolationFlagKey.AtIntersection), "At intersection");
                GridCheck(c.Item(), _model.Flag(ViolationFlagKey.Lane), "Lane");
                GridCheck(c.Item(), _model.Flag(ViolationFlagKey.Straddling), "Straddling");
            });

            row.RelativeItem(1f).Column(c =>
            {
                GridCheck(c.Item(), _model.Flag(ViolationFlagKey.CutCorner), "Cut corner");
                GridCheck(c.Item(), _model.Flag(ViolationFlagKey.IntoWrongLane), "Into wrong lane");
                GridCheck(c.Item(), _model.Flag(ViolationFlagKey.MiddleOfIntersection), "Middle of intersection");
                GridCheck(c.Item(), _model.Flag(ViolationFlagKey.WalkSpeed), "Walk speed");
                GridCheck(c.Item(), _model.Flag(ViolationFlagKey.CutIn), "Cut in");
                GridCheck(c.Item(), _model.Flag(ViolationFlagKey.OnRight), "On right");
                GridCheck(c.Item(), _model.Flag(ViolationFlagKey.WrongLane), "Wrong lane");
            });

            row.RelativeItem(1f).Column(c =>
            {
                GridCheck(c.Item(), _model.Flag(ViolationFlagKey.FromWrongLane), "From wrong lane");
                GridCheck(c.Item(), _model.Flag(ViolationFlagKey.WrongSideOfPavement), "Wrong side of pavement");
                GridCheck(c.Item(), _model.Flag(ViolationFlagKey.Faster), "Faster");
                GridCheck(c.Item(), _model.Flag(ViolationFlagKey.OnHill), "On hill");
                GridCheck(c.Item(), _model.Flag(ViolationFlagKey.OnCurve), "On curve");
            });
        });

        // Other violations
        panel.Item().PaddingTop(2).BorderTop(0.6f).PaddingTop(3).Column(c =>
        {
            // The offense is never cut off (issue #124): the caption sits above a fill that wraps to as many
            // lines as the text needs, in a smaller size for longer text, and text too long for the box
            // goes to a continuation sheet with a pointer here.
            c.Item().Text("OTHER VIOLATIONS (describe)").FontSize(LabelSize);
            c.Item().BorderBottom(LineThickness).MinHeight(9).PaddingHorizontal(1).PaddingBottom(1).AlignBottom()
                .Text(offense.FormText).FontSize(offense.FontSize).LineHeight(1.05f);
            c.Item().PaddingTop(2).Row(row =>
            {
                row.Spacing(8);
                row.RelativeItem().Element(x => Check(x, _model.SourceStateStatute, "State Statute"));
                row.RelativeItem().Element(x => Check(x, _model.SourceLocalOrdinance, "Local Ordinance"));
                if (_section.Inline)
                    row.RelativeItem().Element(x => WrappingField(x, "Sec.", _section.FormText, _section.FontSize));
                else
                    row.RelativeItem();
            });
            // The section is never cut off either (issue #124): too long for its blank (several linked
            // charges' statutes), it takes a line of its own under the boxes, smaller if need be, and past
            // that goes to the continuation sheet with a pointer here.
            if (!_section.Inline)
                c.Item().PaddingTop(1).Element(x => WrappingField(x, "Sec.", _section.FormText, _section.FontSize));
        });
    }

    private void ComposeParking(ColumnDescriptor col)
    {
        col.Item().Row(row =>
        {
            row.Spacing(8);
            row.AutoItem().AlignBottom().Text("PARKING").FontSize(5.8f).Bold();
            row.RelativeItem().Element(c => Check(c, _model.IsParking, "Overtime"));
            row.RelativeItem().Element(c => Check(c, _model.IsParking, "Area"));
            row.RelativeItem().Element(c => Check(c, _model.IsParking, "Double Parking"));
            row.RelativeItem().Element(c => Check(c, _model.IsParking, "Expired Meter"));
        });
    }

    private void ComposeConditionsBox(ColumnDescriptor col)
    {
        // The lower box is flanked on the left by the rotated "Conditions that Increased Seriousness of
        // Violation" label.
        col.Item().Row(row =>
        {
            row.ConstantItem(11).BorderLeft(LineThickness).AlignBottom().PaddingBottom(1)
                .RotateLeft().Text("Conditions that Increased Seriousness of Violation").FontSize(VLabelSize - 0.5f);

            row.RelativeItem().BorderTop(0.6f).PaddingTop(3).Row(inner =>
            {
                inner.Spacing(4);

                inner.RelativeItem().Border(0.6f).Padding(2).Column(c =>
                {
                    c.Item().Text("CONTRIBUTORS TO LAST VIOLATION").FontSize(5.6f).Bold();
                    Check(c.Item(), _model.Flag(ViolationFlagKey.Rain), "Rain");
                    Check(c.Item(), _model.Flag(ViolationFlagKey.Snow), "Snow");
                    Check(c.Item(), _model.Flag(ViolationFlagKey.Ice), "Ice");
                    Check(c.Item(), _model.Flag(ViolationFlagKey.Night), "Night");
                    Check(c.Item(), _model.Flag(ViolationFlagKey.Fog), "Fog");
                });

                inner.RelativeItem().Border(0.6f).Padding(2).Column(c =>
                {
                    c.Item().Text("CAUSED PERSON TO DODGE").FontSize(5.6f).Bold();
                    Check(c.Item(), _model.Flag(ViolationFlagKey.DodgePedestrian), "Pedestrian");
                    Check(c.Item(), _model.Flag(ViolationFlagKey.DodgeDriver), "Driver");
                    Check(c.Item(), _model.Flag(ViolationFlagKey.JustMissedAccident), "Just missed accident");
                });

                inner.RelativeItem(1.15f).Border(0.6f).Padding(2).Column(c =>
                {
                    c.Item().Text("TYPE OF COLLISION").FontSize(5.6f).Bold();
                    Check(c.Item(), _model.Flag(ViolationFlagKey.CollisionPropertyDamage), "PD");
                    Check(c.Item(), _model.Flag(ViolationFlagKey.CollisionPersonalInjury), "PI");
                    Check(c.Item(), _model.Flag(ViolationFlagKey.CollisionFatal), "Fatal");
                    Check(c.Item(), _model.Flag(ViolationFlagKey.CollisionVehicle), "Vehicle");
                    Check(c.Item(), _model.Flag(ViolationFlagKey.HitFixedObject), "Hit fixed object");
                    Check(c.Item(), _model.Flag(ViolationFlagKey.CollisionRightAngle), "Right angle");
                    Check(c.Item(), _model.Flag(ViolationFlagKey.CollisionHeadOn), "Head on");
                    Check(c.Item(), _model.Flag(ViolationFlagKey.CollisionSideswipe), "Sideswipe");
                    Check(c.Item(), _model.Flag(ViolationFlagKey.CollisionRearEnd), "Rear end");
                });
            });
        });
    }

    private void ComposeAreaAndHighway(ColumnDescriptor col)
    {
        col.Item().Row(row =>
        {
            row.Spacing(8);
            row.AutoItem().AlignBottom().Text("AREA:").FontSize(5.8f);
            row.RelativeItem().Element(c => Check(c, _model.AreaBusiness, "Business"));
            row.RelativeItem().Element(c => Check(c, _model.AreaSchool, "School"));
            row.RelativeItem().Element(c => Check(c, _model.AreaResidential, "Residential"));
            row.RelativeItem().Element(c => Check(c, _model.AreaRural, "Rural"));
        });

        col.Item().Row(row =>
        {
            row.Spacing(8);
            row.AutoItem().AlignBottom().Text("HIGHWAY TYPE:").FontSize(5.8f);
            row.RelativeItem().Element(c => Check(c, _model.Highway2Lane, "2 lane undivided"));
            row.RelativeItem().Element(c => Check(c, _model.Highway3Lane, "3 lane undivided"));
            row.RelativeItem().Element(c => Check(c, _model.Highway4Lane, "4 lane undivided"));
            row.RelativeItem().Element(c => Check(c, _model.Highway4LaneDivided, "4 lane divided"));
        });
    }

    // ---- Footer / signatures ----------------------------------------------------------------

    private void ComposeFooter(ColumnDescriptor col)
    {
        col.Item().Text("THE UNDERSIGNED FURTHER STATES THAT HE HAS JUST AND REASONABLE GROUNDS TO BELIEVE, AND DOES BELIEVE, THAT THE PERSON NAMED ABOVE COMMITTED THE OFFENSE HEREIN SET FORTH.")
            .FontSize(BodySize);

        col.Item().Text("CONTRARY TO LAW AND AGAINST THE PEACE AND DIGNITY OF THE STATE. SWORN TO AND SUBSCRIBED BEFORE ME")
            .FontSize(BodySize);

        col.Item().Row(row =>
        {
            row.Spacing(6);
            row.RelativeItem(0.8f).Element(c => Field(c, "THIS", _model.AffidavitSignedDate));
            // Long caption — stack it below the line so it can't crowd out the fill on a narrow row.
            row.RelativeItem(1.7f).Element(c => StackedField(c, "(Signature and identification of officer or other complainant)", _model.ComplainantSignature));
        });

        col.Item().Row(row =>
        {
            row.Spacing(6);
            row.RelativeItem(1.6f).Element(c => StackedField(c, "(Name and title)", _model.OfficerNameAndTitle));
            row.RelativeItem(0.7f).Element(c => StackedField(c, "(Unit No.)", _model.UnitNumber));
        });

        col.Item().Element(c => Field(c, "COURT APPEARANCE", _model.CourtLabel));

        col.Item().Row(row =>
        {
            row.Spacing(6);
            row.RelativeItem(1f).Element(c => Field(c, "DAY OF", _model.CourtAppearanceDay));
            row.RelativeItem(1f).Element(c => Field(c, "AT", _model.CourtAppearanceTime));
        });

        col.Item().Element(c => Field(c, "ADDRESS OF COURT", _model.CourtAddress));

        col.Item().Text("I PROMISE TO APPEAR IN SAID COURT OR BUREAU AT SAID TIME AND PLACE.").FontSize(BodySize);

        col.Item().Element(c => Field(c, "SIGNATURE", _model.DefendantSignature));

        col.Item().Text("NOTICE, UNDERSTANDING THAT FAILURE TO APPEAR CONSTITUTES A SEPARATE OFFENSE.")
            .FontSize(5.6f);
    }

    // ---- Notices to the defendant ------------------------------------------------------------

    /// <summary>
    /// The notices a Texas citation must carry under CCP art. 14.06(b): (4) alternatives to full payment of
    /// the fine and costs for a person unable to pay, and (5) the firearm admonishment, which the article
    /// requires in boldfaced or underlined type or in capital letters (printed in bold, word for word).
    /// The text comes from the agency's state (<c>StateProfile</c>), so it is empty outside Texas. Last, where to make a
    /// compliment or complaint (art. 2B.0053(b)(4)), when the agency has set any of its contacts.
    /// </summary>
    private void ComposeNotices(IContainer container)
    {
        container.Width(FormWidthInches, Unit.Inch).Border(0.8f).Padding(4).Column(col =>
        {
            col.Spacing(3);
            col.Item().Text("NOTICE TO DEFENDANT").FontSize(7.5f).Bold();

            if (!string.IsNullOrWhiteSpace(_model.FineAlternativesNotice))
            {
                col.Item().Text(t =>
                {
                    t.DefaultTextStyle(x => x.FontSize(BodySize + 0.4f).LineHeight(1.1f));
                    t.Span("ALTERNATIVES TO FULL PAYMENT OF FINE AND COSTS. ").Bold();
                    t.Span(_model.FineAlternativesNotice);
                });
            }

            if (!string.IsNullOrWhiteSpace(_model.FirearmAdmonishment))
            {
                // Bold, in the statute's own case: capitals would turn "46.04(b)" into "46.04(B)".
                col.Item().Text(_model.FirearmAdmonishment)
                    .FontSize(BodySize + 0.4f).Bold().LineHeight(1.1f);
            }

            if (!string.IsNullOrWhiteSpace(_model.ComplaintContacts))
            {
                // CCP art. 2B.0053(b)(4): where to make a compliment or complaint about this citation.
                col.Item().Text(t =>
                {
                    t.DefaultTextStyle(x => x.FontSize(BodySize + 0.4f).LineHeight(1.1f));
                    t.Span("Compliments or complaints: ").Bold();
                    t.Span(_model.ComplaintContacts);
                });
            }
        });
    }

    // ---- Draft marking and continuation sheet ----------------------------------------------

    private const string DraftText = "DRAFT — NOT VALID";
    private const string DraftColor = "#B91C1C";
    private const string WatermarkColor = "#40B91C1C";

    private void ComposeDraftBanner(ColumnDescriptor col)
    {
        var reason = _model.MissingElements.Count > 0
            ? "Missing: " + string.Join("; ", _model.MissingElements) + "."
            : "This citation has not been issued.";

        col.Item().Border(0.8f).BorderColor(DraftColor).Padding(2).Column(banner =>
        {
            banner.Item().AlignCenter().Text(DraftText + " AS A CITATION").FontSize(7f).Bold().FontColor(DraftColor);
            banner.Item().Text(reason).FontSize(5.4f).FontColor(DraftColor);
        });
    }

    /// <summary>Diagonal watermark across the form block. Semi-transparent so the entries stay legible.</summary>
    private static void DraftWatermark(IContainer container)
    {
        container.AlignCenter().AlignMiddle().Rotate(-55).Column(mark =>
        {
            mark.Item().AlignCenter().Text("DRAFT").FontSize(44).Bold().FontColor(WatermarkColor);
            mark.Item().AlignCenter().Text("NOT VALID").FontSize(34).Bold().FontColor(WatermarkColor);
        });
    }

    /// <summary>
    /// The full offense text, or the full section, when it is too long for its place on the form. The form
    /// points here, so nothing on the charging document is silently dropped.
    /// </summary>
    private void ComposeContinuation(IContainer container, OffenseLayout offense)
    {
        container.Column(col =>
        {
            col.Spacing(4);
            col.Item().Text("CONTINUATION SHEET").FontSize(10).Bold();
            col.Item().Text(t =>
            {
                t.DefaultTextStyle(x => x.FontSize(BodySize + 1));
                t.Span("UNIFORM TRAFFIC TICKET AND COMPLAINT, CASE NO. ");
                t.Span(Blank(_model.CaseNo)).Bold();
                if (!string.IsNullOrWhiteSpace(_model.FullName))
                {
                    t.Span("   DEFENDANT: ");
                    t.Span(_model.FullName).Bold();
                }
            });
            if (_model.IsDraft)
                col.Item().Text(DraftText).FontSize(10).Bold().FontColor(DraftColor);
            if (offense.NeedsContinuation)
            {
                col.Item().PaddingTop(4).Text("OTHER VIOLATIONS (describe), continued from the citation:").FontSize(LabelSize + 1);
                col.Item().Text(_model.OtherViolations).FontSize(8.5f).LineHeight(1.2f);
            }
            if (_section.NeedsContinuation)
            {
                col.Item().PaddingTop(4).Text("Sec., continued from the citation:").FontSize(LabelSize + 1);
                col.Item().Text(_section.FullText).FontSize(8.5f).LineHeight(1.2f);
            }
        });
    }

    /// <summary>
    /// How the OTHER VIOLATIONS text fits the offense box: full size for up to about three lines,
    /// smaller sizes for longer text, and a continuation sheet past that. The thresholds assume an
    /// average character of 0.55 em in the box's ~169 pt width, which errs towards a smaller size or
    /// the continuation sheet rather than an overfull box.
    /// </summary>
    internal sealed record OffenseLayout(string FormText, float FontSize, bool NeedsContinuation)
    {
        public const string ContinuationPointer = "SEE CONTINUATION SHEET ATTACHED FOR THE FULL OFFENSE DESCRIPTION.";

        public static OffenseLayout For(string? text)
        {
            var value = text?.Trim() ?? string.Empty;
            return value.Length switch
            {
                <= 138 => new OffenseLayout(value, FillSize, false),
                <= 228 => new OffenseLayout(value, 5.4f, false),
                <= 330 => new OffenseLayout(value, 4.6f, false),
                _ => new OffenseLayout(ContinuationPointer, FillSize, true),
            };
        }
    }

    /// <summary>
    /// How the "Sec." text fits the form. A short section prints in its blank beside the State Statute and
    /// Local Ordinance boxes, as on the State form. A longer one (the statutes of several linked charges,
    /// joined with "; ", when the officer left the section blank) takes a line of its own under the boxes,
    /// wrapping to at most two lines at the form size or three at a smaller size, down to 4.6 pt, the
    /// smallest size the offense text uses. Past that it goes to the continuation sheet with a pointer.
    /// The fill wraps rather than clamps at every step, so if the width estimate is ever short the text
    /// takes another line instead of being cut off.
    /// </summary>
    internal sealed record SectionLayout(string FullText, string FormText, float FontSize, bool Inline, bool NeedsContinuation)
    {
        public const string ContinuationPointer = "SEE CONTINUATION SHEET ATTACHED FOR THE FULL SECTION.";

        // Widths in points, from the form's fixed width: the offense panel is about 167 pt inside its
        // border and padding; the blank beside the boxes is a third of that less the spacing, the "Sec."
        // caption and padding (about 35 pt); a line of its own is the panel less the caption (about 152 pt).
        // Each budget keeps a margin for the estimate and, on a wrapped line, for breaking at a word.
        internal const float InlineWidth = 32f;
        internal const float OwnLineWidth = 135f;

        public static SectionLayout For(string? text)
        {
            var value = text?.Trim() ?? string.Empty;
            if (TextWidth.Estimate(value, FillSize) <= InlineWidth)
                return new SectionLayout(value, value, FillSize, Inline: true, NeedsContinuation: false);

            foreach (var (size, lines) in new[] { (FillSize, 2), (5.4f, 3), (4.6f, 3) })
            {
                if (TextWidth.Estimate(value, size) <= OwnLineWidth * lines)
                    return new SectionLayout(value, value, size, Inline: false, NeedsContinuation: false);
            }

            return new SectionLayout(value, ContinuationPointer, FillSize, Inline: false, NeedsContinuation: true);
        }
    }

    /// <summary>
    /// Estimates the printed width of text in the form face. Arimo is metric-compatible with Arial, whose
    /// widths match Helvetica's; these are Helvetica's advance widths in thousandths of an em for printable
    /// ASCII. Any other character counts as a full em, so the estimate errs wide.
    /// </summary>
    internal static class TextWidth
    {
        private static readonly short[] Ascii =
        [
            278, 278, 355, 556, 556, 889, 667, 191, 333, 333, 389, 584, 278, 333, 278, 278, // space to /
            556, 556, 556, 556, 556, 556, 556, 556, 556, 556, 278, 278, 584, 584, 584, 556, // 0 to ?
            1015, 667, 667, 722, 722, 667, 611, 778, 722, 278, 500, 667, 556, 833, 722, 778, // @ to O
            667, 778, 722, 667, 611, 722, 667, 944, 667, 667, 611, 278, 278, 278, 469, 556, // P to _
            333, 556, 556, 500, 556, 556, 278, 556, 556, 222, 222, 500, 222, 833, 556, 556, // ` to o
            556, 556, 333, 500, 278, 556, 500, 722, 500, 500, 500, 334, 260, 334, 584,      // p to ~
        ];

        public static float Estimate(string text, float fontSize)
        {
            var units = 0;
            foreach (var ch in text)
                units += ch is >= ' ' and <= '~' ? Ascii[ch - ' '] : 1000;
            return units * fontSize / 1000f;
        }
    }

    // ---- Reusable primitives ----------------------------------------------------------------

    /// <summary>
    /// A field whose caption sits BELOW the underlined fill (signature-line style). Used where the
    /// caption is too long to sit inline on a narrow row without stealing the fill's width.
    /// </summary>
    private static void StackedField(IContainer container, string caption, string value)
    {
        container.Column(col =>
        {
            col.Item().BorderBottom(LineThickness).MinHeight(11).PaddingHorizontal(1).PaddingBottom(1)
                .AlignBottom().Element(c => Fill(c, value));
            col.Item().Text(caption).FontSize(4.8f).FontColor(Colors.Grey.Darken2);
        });
    }

    /// <summary>A labeled field: small caption followed by an underlined fill carrying the value.</summary>
    private static void Field(IContainer container, string label, string value, int maxLines = 1)
    {
        container.Row(row =>
        {
            if (!string.IsNullOrEmpty(label))
                row.AutoItem().PaddingRight(2).AlignBottom().Text(label).FontSize(LabelSize);

            row.RelativeItem().BorderBottom(LineThickness).MinHeight(9).PaddingBottom(1).PaddingHorizontal(1)
                .AlignBottom().Element(c => Fill(c, value, maxLines));
        });
    }

    /// <summary>
    /// A labeled field whose fill wraps onto further lines instead of being cut off: for a value the
    /// charging document must print in full.
    /// </summary>
    private static void WrappingField(IContainer container, string label, string value, float fontSize)
    {
        container.Row(row =>
        {
            row.AutoItem().PaddingRight(2).AlignBottom().Text(label).FontSize(LabelSize);
            row.RelativeItem().BorderBottom(LineThickness).MinHeight(9).PaddingBottom(1).PaddingHorizontal(1)
                .AlignBottom().Text(value).FontSize(fontSize).LineHeight(1.05f);
        });
    }

    /// <summary>A field with a two-line stacked label (e.g. BIRTH / DATE) sitting left of the fill.</summary>
    private static void StackedLabelField(IContainer container, string labelLine1, string labelLine2, string value)
    {
        container.Row(row =>
        {
            row.AutoItem().PaddingRight(2).AlignBottom().Column(lbl =>
            {
                lbl.Item().Text(labelLine1).FontSize(LabelSize);
                lbl.Item().Text(labelLine2).FontSize(LabelSize);
            });
            row.RelativeItem().BorderBottom(LineThickness).MinHeight(9).PaddingBottom(1).PaddingHorizontal(1)
                .AlignBottom().Element(c => Fill(c, value));
        });
    }

    /// <summary>One underlined fill carrying a primary value, with two trailing sub-labelled fills
    /// (e.g. the driver's-license line: number, then STATE and KIND).</summary>
    private static void SubLabelledFill(IContainer container, string value, string sub1, string sub1Value, string sub2, string sub2Value)
    {
        container.Column(col =>
        {
            col.Item().BorderBottom(LineThickness).MinHeight(9).PaddingBottom(1).PaddingHorizontal(1).AlignBottom().Row(fill =>
            {
                fill.RelativeItem(2.4f).Element(c => Fill(c, value));
                fill.RelativeItem(1f).Element(c => Fill(c, sub1Value));
                fill.RelativeItem(1f).Element(c => Fill(c, sub2Value));
            });
            col.Item().Row(sub =>
            {
                sub.RelativeItem(2.4f).Text(string.Empty);
                sub.RelativeItem(1f).AlignCenter().Text(sub1).FontSize(SubLabelSize);
                sub.RelativeItem(1f).AlignCenter().Text(sub2).FontSize(SubLabelSize);
            });
        });
    }

    /// <summary>A single-line, single-size data fill that truncates rather than wrapping or expanding —
    /// a long value must never grow a row and shift its neighbours.</summary>
    private static void Fill(IContainer container, string? value, int maxLines = 1)
    {
        container.Text(t =>
        {
            t.ClampLines(maxLines);
            t.Span(value ?? string.Empty).FontSize(FillSize);
        });
    }

    /// <summary>A checkbox followed by its caption.</summary>
    private static void Check(IContainer container, bool on, string caption)
    {
        container.Row(row =>
        {
            row.ConstantItem(8).AlignBottom().Element(c => Box(c, on));
            // LineHeight < 1 compresses captions that wrap to 2-3 lines in the narrow grid columns,
            // keeping the form short enough that the Letter front fits on a single page.
            row.RelativeItem().PaddingLeft(2).AlignBottom().Text(caption).FontSize(CheckSize).LineHeight(0.95f);
        });
    }

    /// <summary>An inline underlined blank: the value, or non-breaking spaces so an empty blank still shows its line.</summary>
    private static string Blank(string value)
        => string.IsNullOrWhiteSpace(value) ? new string('\u00A0', 18) : value;

    /// <summary>
    /// A checkbox in the dense offense grid: slightly smaller caption type than <see cref="Check"/>, and the box
    /// aligned with the caption's first line rather than its last, so multi-line captions read as one item.
    /// </summary>
    private static void GridCheck(IContainer container, bool on, string caption)
    {
        container.PaddingBottom(0.6f).Row(row =>
        {
            row.ConstantItem(8).AlignTop().Element(c => Box(c, on));
            row.RelativeItem().PaddingLeft(1.5f).AlignTop().Text(caption).FontSize(GridCheckSize).LineHeight(0.95f);
        });
    }

    /// <summary>A caption followed by its checkbox (master order for COMMERCIAL VEHICLE / HAZARDOUS MATERIAL).</summary>
    private static void CheckAfter(IContainer container, bool on, string caption)
    {
        container.Row(row =>
        {
            row.AutoItem().AlignBottom().PaddingRight(2).Text(caption).FontSize(CheckSize);
            row.AutoItem().AlignBottom().Element(c => Box(c, on));
        });
    }

    private static void Box(IContainer container, bool on)
    {
        var box = container.Width(7).Height(7).Border(0.6f).AlignCenter().AlignMiddle();

        // Only emit a text line when the box is ticked. An empty Text still reserves a full line
        // box, and at this size the rendering font's line height can exceed the 7pt box height —
        // which throws a layout exception under fonts with taller metrics than Arial. LineHeight(1)
        // pins the line box to the glyph size so the "X" fits.
        if (on)
            box.Text("X").FontSize(5.5f).LineHeight(1f).Bold();
    }
}
