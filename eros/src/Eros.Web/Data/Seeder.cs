using System.Text;
using Eros.Web.Domain;
using Eros.Web.Infrastructure;
using Eros.Web.Services;

namespace Eros.Web.Data;

/// <summary>Loads the reference data of spec section 11 (reference date Mon 26 Oct 2026).</summary>
public static class Seeder
{
    public const string SeedPassword = "Test@1234";

    public static void Seed(ErosDb db, IClock clock, FileStore files)
    {
        var tz = clock.Zone;
        DateTime At(int y, int m, int d, int h = 10, int min = 0) =>
            TimeZoneInfo.ConvertTimeToUtc(new DateTime(y, m, d, h, min, 0, DateTimeKind.Unspecified), tz);

        // departments
        var it = new Department { NameEn = "IT", NameAr = "تقنية المعلومات" };
        var hr = new Department { NameEn = "HR", NameAr = "الموارد البشرية" };
        var sales = new Department { NameEn = "Sales", NameAr = "المبيعات" };
        var mgmt = new Department { NameEn = "Management", NameAr = "الإدارة" };
        db.Departments.AddRange(it, hr, sales, mgmt);

        // users (all share the same seed password)
        var hash = AuthService.Hash(SeedPassword);
        User U(string no, string en, string? ar, string email, Role role, Department dept, string title, DateOnly hire) => new()
        {
            EmployeeNo = no, NameEn = en, NameAr = ar, Email = email, Role = role, Department = dept, JobTitle = title, HireDate = hire,
            PasswordHash = hash, PasswordHistory = hash, CreatedAt = At(2026, 1, 1)
        };
        var omar = U("EMP-0001", "Omar Hassan", "عمر حسن", "ceo@eros.test", Role.Manager, mgmt, "Chief Executive Officer", new(2015, 1, 1));
        var karim = U("EMP-0002", "Karim Adel", "كريم عادل", "mgr.it@eros.test", Role.Manager, it, "IT Manager", new(2018, 3, 15));
        var laila = U("EMP-0003", "Laila Samir", "ليلى سمير", "mgr.sales@eros.test", Role.Manager, sales, "Sales Manager", new(2019, 6, 1));
        var hana = U("EMP-0004", "Hana Fathy", "هنا فتحي", "hr@eros.test", Role.HrOfficer, hr, "HR Officer", new(2020, 2, 10));
        var tarek = U("EMP-0005", "Tarek Nabil", "طارق نبيل", "hr2@eros.test", Role.HrOfficer, hr, "HR Officer", new(2021, 5, 5));
        var sara = U("EMP-0006", "Sara Mostafa", "سارة مصطفى", "admin@eros.test", Role.Admin, it, "System Administrator", new(2017, 9, 1));
        var youssef = U("EMP-0007", "Youssef Ali", "يوسف علي", "emp1@eros.test", Role.Employee, it, "Software Engineer", new(2022, 4, 1));
        var mona = U("EMP-0008", "Mona Ibrahim", "منى إبراهيم", "emp2@eros.test", Role.Employee, it, "QA Engineer", new(2026, 8, 1));
        var ali = U("EMP-0009", "Ali Mahmoud", "علي محمود", "emp3@eros.test", Role.Employee, sales, "Sales Executive", new(2023, 1, 15));
        var nour = U("EMP-0010", "Nour Khaled", null, "emp.nomgr@eros.test", Role.Employee, sales, "Sales Executive", new(2024, 7, 1));
        var locked = U("EMP-0011", "Ahmed Locked", "أحمد مقفل", "locked@eros.test", Role.Employee, sales, "Sales Executive", new(2023, 3, 1));
        var former = U("EMP-0012", "Rana Former", "رنا سابقة", "inactive@eros.test", Role.Employee, it, "Support Engineer", new(2020, 1, 1));
        locked.LockedUntil = new DateTime(2099, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        former.Status = UserStatus.Inactive;
        db.Users.AddRange(omar, karim, laila, hana, tarek, sara, youssef, mona, ali, nour, locked, former);
        db.SaveChanges();

        karim.ManagerId = omar.Id; laila.ManagerId = omar.Id; hana.ManagerId = omar.Id; tarek.ManagerId = omar.Id;
        sara.ManagerId = karim.Id; youssef.ManagerId = karim.Id; mona.ManagerId = karim.Id; former.ManagerId = karim.Id;
        ali.ManagerId = laila.Id; locked.ManagerId = laila.Id;

        // leave balances 2026
        db.LeaveBalances.AddRange(
            new LeaveBalance { UserId = youssef.Id, Year = 2026, LeaveType = LeaveType.Annual, Entitlement = 21, CarryOver = 3 },
            new LeaveBalance { UserId = ali.Id, Year = 2026, LeaveType = LeaveType.Annual, Entitlement = 21, OpeningUsed = 20 },
            new LeaveBalance { UserId = ali.Id, Year = 2026, LeaveType = LeaveType.Sick, Entitlement = 15, OpeningUsed = 14 });

        // public holidays
        db.Holidays.AddRange(
            new Holiday { Date = new(2026, 10, 6), NameEn = "Armed Forces Day", NameAr = "عيد القوات المسلحة" },
            new Holiday { Date = new(2026, 11, 15), NameEn = "Company Founding Day", NameAr = "يوم تأسيس الشركة" },
            new Holiday { Date = new(2026, 12, 31), NameEn = "Year-end Closing Day", NameAr = "يوم إغلاق نهاية العام" },
            new Holiday { Date = new(2027, 1, 7), NameEn = "Coptic Christmas", NameAr = "عيد الميلاد المجيد" },
            new Holiday { Date = new(2027, 1, 25), NameEn = "Revolution Day", NameAr = "عيد الثورة" },
            new Holiday { Date = new(2027, 1, 29), NameEn = "Weekend Holiday Sample", NameAr = "عطلة في نهاية الأسبوع" });

        // catalog
        CatalogItem C(string code, string en, string ar, CatalogCategory cat, decimal price, int max, bool active = true) =>
            new() { Code = code, NameEn = en, NameAr = ar, Category = cat, UnitPrice = price, MaxPerOrder = max, Active = active };
        var laptop = C("IT-001", "Laptop 14\"", "حاسب محمول 14 بوصة", CatalogCategory.It, 32_000m, 1);
        var monitor = C("IT-002", "Monitor 27\"", "شاشة 27 بوصة", CatalogCategory.It, 7_500m, 2);
        var keyboard = C("IT-003", "Keyboard", "لوحة مفاتيح", CatalogCategory.It, 850m, 5);
        var mouse = C("IT-004", "Mouse", "فأرة", CatalogCategory.It, 450m, 5);
        var headset = C("IT-005", "Headset", "سماعة رأس", CatalogCategory.It, 1_299.99m, 2);
        var paper = C("OF-001", "A4 Paper box", "صندوق ورق A4", CatalogCategory.OfficeSupplies, 320.50m, 10);
        var pens = C("OF-002", "Pens pack", "علبة أقلام", CatalogCategory.OfficeSupplies, 75.25m, 10);
        var stapler = C("OF-003", "Stapler", "دباسة", CatalogCategory.OfficeSupplies, 120m, 5, active: false);
        var chair = C("FU-001", "Ergonomic chair", "كرسي مريح", CatalogCategory.Furniture, 9_200m, 1);
        db.CatalogItems.AddRange(laptop, monitor, keyboard, mouse, headset, paper, pens, stapler, chair);
        db.SaveChanges();

        // requests
        Request R(string no, RequestType type, User owner, DateTime created) => new()
        {
            RequestNo = no, Type = type, OwnerId = owner.Id, Owner = owner, CreatedAt = created, UpdatedAt = created, Status = RequestStatus.Draft
        };
        void Audit(Request r, string action, User? actor, RequestStatus? from, RequestStatus to, DateTime at, string? comment = null)
        {
            r.Audit.Add(new AuditEntry { Action = action, ActorId = actor?.Id, FromStatus = from, ToStatus = to, Comment = comment, CreatedAt = at });
            r.Status = to;
            r.UpdatedAt = at;
            r.Version = r.Audit.Count;
        }
        void Submit(Request r, DateTime at, ApprovalStep step, User? approver)
        {
            r.SubmittedAt = at;
            r.StepEnteredAt = at;
            r.CurrentStep = step;
            r.CurrentApproverId = approver?.Id;
            var to = step switch
            {
                ApprovalStep.Manager => RequestStatus.PendingManager,
                ApprovalStep.Hr => RequestStatus.PendingHr,
                _ => RequestStatus.PendingAdmin
            };
            Audit(r, "SUBMITTED", r.Owner, RequestStatus.Draft, to, at);
        }
        void Final(Request r, string action, User actor, RequestStatus to, DateTime at, string? comment = null)
        {
            var from = r.Status;
            r.CurrentStep = ApprovalStep.None;
            r.CurrentApproverId = null;
            r.FinalDecisionAt = at;
            Audit(r, action, actor, from, to, at, comment);
        }
        LeaveDetail Leave(LeaveType t, DateOnly s, DateOnly e, decimal days, bool half = false) =>
            new() { LeaveType = t, StartDate = s, EndDate = e, WorkingDays = days, HalfDay = half };
        void Lines(Request r, params (CatalogItem Item, int Qty)[] lines)
        {
            foreach (var (item, qty) in lines)
                r.Lines.Add(new OrderLine { CatalogItemId = item.Id, UnitPrice = item.UnitPrice, Quantity = qty, LineTotal = item.UnitPrice * qty });
            var t = OrderMath.Totals(lines.Select(l => (l.Item.UnitPrice, l.Qty)));
            r.Order!.Subtotal = t.Subtotal; r.Order.Vat = t.Vat; r.Order.Total = t.Total;
        }

        var lv1 = R("LV-2026-00001", RequestType.Leave, youssef, At(2026, 9, 1));
        lv1.Leave = Leave(LeaveType.Annual, new(2026, 9, 14), new(2026, 9, 16), 3);
        Audit(lv1, "CREATED", youssef, null, RequestStatus.Draft, At(2026, 9, 1));
        Submit(lv1, At(2026, 9, 1, 10, 5), ApprovalStep.Manager, karim);
        Final(lv1, "APPROVED", karim, RequestStatus.Approved, At(2026, 9, 2, 9));

        var lv2 = R("LV-2026-00002", RequestType.Leave, youssef, At(2026, 10, 25, 9));
        lv2.Leave = Leave(LeaveType.Annual, new(2026, 11, 16), new(2026, 11, 18), 3);
        lv2.Leave.Reason = "Family trip";
        Audit(lv2, "CREATED", youssef, null, RequestStatus.Draft, At(2026, 10, 25, 9));
        Submit(lv2, At(2026, 10, 25, 9, 5), ApprovalStep.Manager, karim);

        var lv3 = R("LV-2026-00003", RequestType.Leave, ali, At(2026, 10, 12, 8));
        lv3.Leave = Leave(LeaveType.Sick, new(2026, 10, 12), new(2026, 10, 12), 1);
        Audit(lv3, "CREATED", ali, null, RequestStatus.Draft, At(2026, 10, 12, 8));
        Submit(lv3, At(2026, 10, 12, 8, 5), ApprovalStep.Manager, laila);
        Final(lv3, "REJECTED", laila, RequestStatus.Rejected, At(2026, 10, 13, 11), "The team was not informed on the day of absence.");

        var lv4 = R("LV-2026-00004", RequestType.Leave, mona, At(2026, 10, 20, 12));
        lv4.Leave = Leave(LeaveType.Annual, new(2026, 11, 9), new(2026, 11, 10), 2);
        Audit(lv4, "CREATED", mona, null, RequestStatus.Draft, At(2026, 10, 20, 12));
        Submit(lv4, At(2026, 10, 20, 12, 5), ApprovalStep.Manager, karim);
        lv4.CurrentStep = ApprovalStep.None; lv4.CurrentApproverId = null;
        lv4.ReturnComment = "Please pick dates after the release";
        Audit(lv4, "RETURNED", karim, RequestStatus.PendingManager, RequestStatus.Returned, At(2026, 10, 21, 10), lv4.ReturnComment);

        var lv5 = R("LV-2026-00005", RequestType.Leave, youssef, At(2026, 10, 24, 15));
        lv5.Leave = Leave(LeaveType.Annual, new(2026, 12, 1), new(2026, 12, 1), 0.5m, half: true);
        Audit(lv5, "CREATED", youssef, null, RequestStatus.Draft, At(2026, 10, 24, 15));

        var po1 = R("PO-2026-00001", RequestType.Order, youssef, At(2026, 10, 21, 11));
        po1.Order = new OrderDetail { Location = DeliveryLocation.CairoHq, NeededBy = new(2026, 11, 10), Justification = "Back pain — ergonomic chair recommended by the company doctor." };
        Lines(po1, (chair, 1));
        Audit(po1, "CREATED", youssef, null, RequestStatus.Draft, At(2026, 10, 21, 11));
        Submit(po1, At(2026, 10, 21, 11, 5), ApprovalStep.Manager, karim);
        po1.CurrentStep = ApprovalStep.Admin; po1.CurrentApproverId = null; po1.StepEnteredAt = At(2026, 10, 22, 9);
        Audit(po1, "APPROVED", karim, RequestStatus.PendingManager, RequestStatus.PendingAdmin, At(2026, 10, 22, 9));

        var po2 = R("PO-2026-00002", RequestType.Order, ali, At(2026, 9, 20, 10));
        po2.Order = new OrderDetail { Location = DeliveryLocation.AlexandriaBranch, NeededBy = new(2026, 9, 30), SupplierRef = "SUP-88341", DeliveryDate = new(2026, 9, 28) };
        Lines(po2, (keyboard, 1), (mouse, 1));
        Audit(po2, "CREATED", ali, null, RequestStatus.Draft, At(2026, 9, 20, 10));
        Submit(po2, At(2026, 9, 20, 10, 5), ApprovalStep.Manager, laila);
        Final(po2, "APPROVED", laila, RequestStatus.Approved, At(2026, 9, 21, 9));
        Audit(po2, "ORDERED", sara, RequestStatus.Approved, RequestStatus.Ordered, At(2026, 9, 22, 13), "SUP-88341");
        Audit(po2, "DELIVERED", sara, RequestStatus.Ordered, RequestStatus.Delivered, At(2026, 9, 28, 15));

        var po3 = R("PO-2026-00003", RequestType.Order, youssef, At(2026, 10, 20, 10));
        po3.Order = new OrderDetail { Location = DeliveryLocation.Remote, HomeAddress = "12 Nile Street, Maadi, Cairo", NeededBy = new(2026, 11, 5) };
        Lines(po3, (headset, 2));
        Audit(po3, "CREATED", youssef, null, RequestStatus.Draft, At(2026, 10, 20, 10));
        Submit(po3, At(2026, 10, 20, 10, 5), ApprovalStep.Manager, karim);

        var doc1 = R("DOC-2026-00001", RequestType.Document, mona, At(2026, 10, 25, 13));
        doc1.Document = new DocumentDetail { DocumentType = DocumentType.ExperienceLetter, Language = DocumentLanguage.En, Copies = 1, Purpose = "Bank account opening" };
        Audit(doc1, "CREATED", mona, null, RequestStatus.Draft, At(2026, 10, 25, 13));
        Submit(doc1, At(2026, 10, 25, 13, 5), ApprovalStep.Hr, null);

        var doc2 = R("DOC-2026-00002", RequestType.Document, youssef, At(2026, 10, 5, 9));
        doc2.Document = new DocumentDetail { DocumentType = DocumentType.SalaryCertificate, Language = DocumentLanguage.Ar, Copies = 1, IncludeSalary = true };
        Audit(doc2, "CREATED", youssef, null, RequestStatus.Draft, At(2026, 10, 5, 9));
        Submit(doc2, At(2026, 10, 5, 9, 5), ApprovalStep.Hr, null);
        var pdf = MinimalPdf("Salary Certificate - Youssef Ali - EMP-0007");
        doc2.Attachments.Add(new Attachment
        {
            Kind = AttachmentKind.IssuedDocument, FileName = "salary-certificate-EMP-0007.pdf", ContentType = "application/pdf",
            SizeBytes = pdf.Length, StoragePath = files.Save(pdf), UploadedById = hana.Id, UploadedAt = At(2026, 10, 7, 12)
        });
        Final(doc2, "COMPLETED", hana, RequestStatus.Completed, At(2026, 10, 7, 12));

        db.Requests.AddRange(lv1, lv2, lv3, lv4, lv5, po1, po2, po3, doc1, doc2);
        db.Sequences.AddRange(
            new NumberSequence { Prefix = "LV", Year = 2026, Last = 5 },
            new NumberSequence { Prefix = "PO", Year = 2026, Last = 3 },
            new NumberSequence { Prefix = "DOC", Year = 2026, Last = 2 });

        // notifications reflecting the seeded history
        void N(User u, Request r, string evt, DateTime at, bool read = false) =>
            db.Notifications.Add(new Notification { UserId = u.Id, Request = r, Event = evt, CreatedAt = at, Read = read });
        N(youssef, lv1, Events.Approved, At(2026, 9, 2, 9), read: true);
        N(karim, lv2, Events.Submitted, At(2026, 10, 25, 9, 5));
        N(ali, lv3, Events.Rejected, At(2026, 10, 13, 11));
        N(mona, lv4, Events.Returned, At(2026, 10, 21, 10));
        N(sara, po1, Events.WaitingApproval, At(2026, 10, 22, 9));
        N(youssef, po1, Events.StepApproved, At(2026, 10, 22, 9));
        N(karim, po3, Events.Submitted, At(2026, 10, 20, 10, 5));
        N(hana, doc1, Events.Submitted, At(2026, 10, 25, 13, 5));
        N(tarek, doc1, Events.Submitted, At(2026, 10, 25, 13, 5));
        N(youssef, doc2, Events.Completed, At(2026, 10, 7, 12));
        db.SaveChanges();
    }

    /// <summary>A tiny valid one-page PDF showing <paramref name="text"/>.</summary>
    public static byte[] MinimalPdf(string text)
    {
        var content = $"BT /F1 18 Tf 72 720 Td ({text.Replace("(", "").Replace(")", "")}) Tj ET";
        var objects = new[]
        {
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R /Resources << /Font << /F1 5 0 R >> >> >>",
            $"<< /Length {content.Length} >>\nstream\n{content}\nendstream",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
        };
        var sb = new StringBuilder("%PDF-1.4\n");
        var offsets = new List<int>();
        for (var i = 0; i < objects.Length; i++)
        {
            offsets.Add(Encoding.ASCII.GetByteCount(sb.ToString()));
            sb.Append($"{i + 1} 0 obj\n{objects[i]}\nendobj\n");
        }
        var xref = Encoding.ASCII.GetByteCount(sb.ToString());
        sb.Append($"xref\n0 {objects.Length + 1}\n0000000000 65535 f \n");
        foreach (var o in offsets) sb.Append($"{o:D10} 00000 n \n");
        sb.Append($"trailer\n<< /Size {objects.Length + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        return Encoding.ASCII.GetBytes(sb.ToString());
    }
}
