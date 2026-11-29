using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace LibraryProject
{

    // 0. ВЛАСНІ ВИНЯТКИ ПРЕДМЕТНОЇ ОБЛАСТІ (ПР №3)

    // Базовий виняток предметної області: порушення бізнес-правил
    public class DomainException : Exception
    {
        public DomainException(string message) : base(message) { }
    }

    // Помилка валідації даних (порожня назва, від'ємна кількість сторінок тощо)
    public class ValidationException : DomainException
    {
        public string PropertyName { get; }

        public ValidationException(string propertyName, string message) : base(message)
        {
            PropertyName = propertyName;
        }
    }

    // Сутність (читача / матеріал) не знайдено
    public class EntityNotFoundException : DomainException
    {
        public string EntityName { get; }
        public int EntityId { get; }

        public EntityNotFoundException(string entityName, int entityId)
            : base($"{entityName} з ID {entityId} не знайдено.")
        {
            EntityName = entityName;
            EntityId = entityId;
        }
    }

    // Порушення бізнес-правила: матеріал уже виданий
    public class ItemNotAvailableException : DomainException
    {
        public int ItemId { get; }

        public ItemNotAvailableException(int itemId)
            : base($"Матеріал з ID {itemId} вже виданий іншому читачу!")
        {
            ItemId = itemId;
        }
    }

    // Об'єкт результату операції (fault-tolerant підхід)
    public class Result<T>
    {
        private readonly T _value;

        public bool IsSuccess { get; }
        public bool IsFailure => !IsSuccess;
        public string Error { get; }

        public T Value
        {
            get
            {
                if (IsFailure)
                    throw new InvalidOperationException("Неможливо отримати значення невдалого результату.");
                return _value;
            }
        }

        private Result(bool isSuccess, T value, string error)
        {
            IsSuccess = isSuccess;
            _value = value;
            Error = error;
        }

        public static Result<T> Success(T value) => new Result<T>(true, value, null);
        public static Result<T> Failure(string error) => new Result<T>(false, default(T), error);
    }


    // 1. СТАТИЧНІ ІНФРАСТРУКТУРНІ КОМПОНЕНТИ

    public static class IdGenerator
    {
        private static int _currentId = 0;
        public static int GetNextId() => ++_currentId;
    }

    public static class Validator
    {
        public static void EnsurePositive(int value, string propertyName)
        {
            if (value <= 0)
                throw new ValidationException(propertyName, $"{propertyName} має бути більшою за 0.");
        }

        public static void EnsureNotEmpty(string value, string propertyName)
        {
            if (string.IsNullOrWhiteSpace(value))
                throw new ValidationException(propertyName, $"{propertyName} не може бути порожнім.");
        }
    }

    // 2. БАЗОВІ ТА ДОМЕННІ КЛАСИ

    public abstract class Entity
    {
        public int Id { get; set; }
    }

    public class LibraryItem : Entity
    {
        private string _title;
        public string Title
        {
            get => _title;
            set
            {
                Validator.EnsureNotEmpty(value, "Назва");
                _title = value;
            }
        }
        public bool IsAvailable { get; set; } = true;

        public virtual string GetInfo()
        {
            return $"[ID: {Id}] Назва: '{Title}'";
        }
    }

    public class Book : LibraryItem
    {
        public string Author { get; private set; }
        private int _pages;
        public int Pages
        {
            get => _pages;
            set
            {
                Validator.EnsurePositive(value, "Кількість сторінок");
                _pages = value;
            }
        }

        public Book(string title, string author, int pages)
        {
            Validator.EnsureNotEmpty(author, "Автор");
            Title = title;
            Author = author;
            Pages = pages;
        }

        public override string GetInfo() => $"КНИГА -> {base.GetInfo()}, Автор: {Author}, Сторінок: {Pages}";
    }

    public class Magazine : LibraryItem
    {
        private int _issueNumber;
        public int IssueNumber
        {
            get => _issueNumber;
            set
            {
                Validator.EnsurePositive(value, "Номер випуску");
                _issueNumber = value;
            }
        }

        public Magazine(string title, int issueNumber)
        {
            Title = title;
            IssueNumber = issueNumber;
        }

        public override string GetInfo() => $"ЖУРНАЛ -> {base.GetInfo()}, Випуск №{IssueNumber}";
    }

    public class Reader : Entity
    {
        private string _name;
        public string Name
        {
            get => _name;
            set
            {
                Validator.EnsureNotEmpty(value, "Ім'я читача");
                _name = value;
            }
        }
    }

    public class Loan : Entity
    {
        public int ItemId { get; set; }
        public int ReaderId { get; set; }
        public DateTime IssueDate { get; set; }
    }


    // 3. УЗАГАЛЬНЕНИЙ РЕПОЗИТОРІЙ (GENERICS)

    public class Repository<T> where T : Entity
    {
        private readonly List<T> _items = new List<T>();

        public void Add(T item)
        {
            if (item.Id == 0)
            {
                item.Id = IdGenerator.GetNextId();
            }
            _items.Add(item);
        }

        public T GetById(int id)
        {
            return _items.FirstOrDefault(i => i.Id == id);
        }

        public List<T> GetAll()
        {
            return _items;
        }
    }


    // 4. СЕРВІСНИЙ ШАР ТА ГОЛОВНА ПРОГРАМА

    public class LibraryService
    {
        private readonly Repository<LibraryItem> _itemRepo = new Repository<LibraryItem>();
        private readonly Repository<Reader> _readerRepo = new Repository<Reader>();
        private readonly Repository<Loan> _loanRepo = new Repository<Loan>();

        public void AddItem(LibraryItem item) => _itemRepo.Add(item);
        public void AddReader(Reader reader) => _readerRepo.Add(reader);

        // Доступ до даних для модуля звітності
        public List<LibraryItem> GetAllItems() => _itemRepo.GetAll();
        public List<Reader> GetAllReaders() => _readerRepo.GetAll();
        public List<Loan> GetAllLoans() => _loanRepo.GetAll();

        public List<LibraryItem> GetAllAvailableItems()
        {
            return _itemRepo.GetAll().Where(i => i.IsAvailable).ToList();
        }

        // Підхід 1: виняток як помилка виконання (кидає DomainException)
        public Loan BorrowItem(int readerId, int itemId)
        {
            var reader = _readerRepo.GetById(readerId);
            var item = _itemRepo.GetById(itemId);

            if (reader == null)
                throw new EntityNotFoundException("Читача", readerId);
            if (item == null)
                throw new EntityNotFoundException("Матеріал", itemId);

            if (!item.IsAvailable)
                throw new ItemNotAvailableException(itemId);

            item.IsAvailable = false;
            var loan = new Loan
            {
                ItemId = item.Id,
                ReaderId = reader.Id,
                IssueDate = DateTime.Now
            };
            _loanRepo.Add(loan);
            return loan;
        }

        // Підхід 2: Result<T> — очікувана помилка повертається як результат, а не кидається
        public Result<Loan> TryBorrowItem(int readerId, int itemId)
        {
            try
            {
                return Result<Loan>.Success(BorrowItem(readerId, itemId));
            }
            catch (DomainException ex)
            {
                return Result<Loan>.Failure(ex.Message);
            }
        }

        // Безпечне створення і додавання книги з користувацьких даних
        public Result<Book> TryAddBook(string title, string author, int pages)
        {
            try
            {
                var book = new Book(title, author, pages);
                AddItem(book);
                return Result<Book>.Success(book);
            }
            catch (ValidationException ex)
            {
                return Result<Book>.Failure(ex.Message);
            }
        }
    }


    // 5. МОДУЛЬ ЗВІТНОСТІ ТА ЕКСПОРТУ ДАНИХ (ЛР №2)

    public class ReportException : Exception
    {
        public ReportException(string message, Exception inner) : base(message, inner) { }
    }

    public class ReportService
    {
        private const string Header = "Id;Тип;Назва;Деталі;Статус;Читач;Дата видачі";
        private readonly LibraryService _service;

        public ReportService(LibraryService service)
        {
            _service = service;
        }

        // Підсумкова статистика
        public string GetSummary()
        {
            var items = _service.GetAllItems();
            int total = items.Count;
            int available = items.Count(i => i.IsAvailable);
            return $"Всього матеріалів: {total}, доступно: {available}, видано: {total - available}";
        }

        // Формує звіт і зберігає його у CSV-файл. Повертає кількість записаних рядків.
        public int ExportToCsv(string path)
        {
            var items = _service.GetAllItems();
            var readers = _service.GetAllReaders();
            var loans = _service.GetAllLoans();

            try
            {
                // UTF-8 з BOM, щоб Excel коректно відображав українські літери
                using (var writer = new StreamWriter(path, false, new UTF8Encoding(true)))
                {
                    writer.WriteLine(Header);

                    foreach (var item in items)
                    {
                        string type = "Інше";
                        string details = "";

                        if (item is Book book)
                        {
                            type = "Книга";
                            details = $"Автор: {book.Author}, сторінок: {book.Pages}";
                        }
                        else if (item is Magazine magazine)
                        {
                            type = "Журнал";
                            details = $"Випуск №{magazine.IssueNumber}";
                        }

                        var loan = loans.FirstOrDefault(l => l.ItemId == item.Id);
                        var reader = loan == null ? null : readers.FirstOrDefault(r => r.Id == loan.ReaderId);

                        string status = item.IsAvailable ? "Доступний" : "Виданий";
                        string readerName = reader != null ? reader.Name : "";
                        string issueDate = loan != null ? loan.IssueDate.ToString("yyyy-MM-dd HH:mm") : "";

                        writer.WriteLine(string.Join(";",
                            item.Id, type, Escape(item.Title), Escape(details), status, Escape(readerName), issueDate));
                    }
                }

                return items.Count;
            }
            catch (Exception ex) when (IsIoError(ex))
            {
                throw ConvertException(ex);
            }
        }

        // Зчитує збережений звіт
        public string[] ReadReport(string path)
        {
            try
            {
                return File.ReadAllLines(path, Encoding.UTF8);
            }
            catch (Exception ex) when (IsIoError(ex))
            {
                throw ConvertException(ex);
            }
        }

        // Перевіряє коректність файлу: заголовок і кількість записів
        public bool Verify(string path, out string message)
        {
            string[] lines = ReadReport(path);

            if (lines.Length == 0 || lines[0] != Header)
            {
                message = "Файл пошкоджений: некоректний заголовок.";
                return false;
            }

            int expected = _service.GetAllItems().Count;
            int actual = lines.Length - 1;

            if (actual != expected)
            {
                message = $"Кількість записів не збігається: у файлі {actual}, у системі {expected}.";
                return false;
            }

            message = $"Файл коректний. Записів: {actual}.";
            return true;
        }

        // Екранування значень для CSV
        private static string Escape(string value)
        {
            if (value.Contains(";") || value.Contains("\""))
                return "\"" + value.Replace("\"", "\"\"") + "\"";
            return value;
        }

        private static bool IsIoError(Exception ex)
        {
            return ex is IOException
                || ex is UnauthorizedAccessException
                || ex is ArgumentException
                || ex is NotSupportedException;
        }

        private static ReportException ConvertException(Exception ex)
        {
            if (ex is UnauthorizedAccessException)
                return new ReportException("Немає доступу до файлу або директорії.", ex);
            if (ex is DirectoryNotFoundException)
                return new ReportException("Директорію не знайдено.", ex);
            if (ex is FileNotFoundException)
                return new ReportException("Файл не знайдено.", ex);
            if (ex is PathTooLongException)
                return new ReportException("Шлях до файлу занадто довгий.", ex);
            if (ex is ArgumentException || ex is NotSupportedException)
                return new ReportException("Некоректний шлях до файлу.", ex);

            return new ReportException("Помилка вводу/виводу (файл може бути зайнятий іншою програмою).", ex);
        }
    }

    class Program
    {
        // Папка та файл, де зберігається інформація про те, хто що взяв
        const string StorageFolder = @"C:\Users\Lenovo\Documents\C#";
        static readonly string StoragePath = Path.Combine(StorageFolder, "report.csv");

        static void Main()
        {
            LibraryService service = new LibraryService();
            ReportService reportService = new ReportService(service);


            service.AddItem(new Book("1984", "Джордж Орвелл", 328));
            service.AddItem(new Book("Кобзар", "Тарас Шевченко", 720));
            service.AddItem(new Magazine("Forbes Україна", 12));

            var reader = new Reader();
            reader.Name = "Іван Франко";
            service.AddReader(reader);
            Console.WriteLine($"Тестовий читач: {reader.Name} (ID: {reader.Id})");

            // Створюємо папку для збереження даних, якщо її ще немає
            try
            {
                Directory.CreateDirectory(StorageFolder);
                Console.WriteLine($"Папка для даних: {StorageFolder}");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"УВАГА: не вдалося створити папку {StorageFolder}: {ex.Message}");
            }

            while (true)
            {
                Console.WriteLine("\n=== МЕНЮ БІБЛІОТЕКИ (Пр №3) ===");
                Console.WriteLine("1. Показати всі доступні матеріали");
                Console.WriteLine("2. Оформити видачу матеріалу читачу (через винятки)");
                Console.WriteLine("3. Зберегти звіт у файл (CSV)");
                Console.WriteLine("4. Прочитати та перевірити збережений звіт");
                Console.WriteLine("5. Оформити видачу безпечно (через Result)");
                Console.WriteLine("6. Демонстраційний сценарій");
                Console.WriteLine("0. Вийти");
                Console.Write("Ваш вибір: ");

                string choice = Console.ReadLine();

                try
                {
                    switch (choice)
                    {
                        case "1":
                            var availableItems = service.GetAllAvailableItems();
                            Console.WriteLine("\n--- ДОСТУПНІ МАТЕРІАЛИ ---");
                            foreach (var item in availableItems)
                            {
                                Console.WriteLine(item.GetInfo());
                            }
                            break;

                        case "2":
                            Console.Write("\nВведіть ID читача: ");
                            int readerId = int.Parse(Console.ReadLine());

                            Console.Write("Введіть ID матеріалу (книги/журналу): ");
                            int itemId = int.Parse(Console.ReadLine());

                            service.BorrowItem(readerId, itemId);
                            Console.WriteLine("Успіх! Матеріал видано.");
                            AutoSave(reportService);
                            break;

                        case "3":
                            Console.Write($"\nВведіть шлях до файлу (Enter = {StoragePath}): ");
                            string savePath = Console.ReadLine();
                            if (string.IsNullOrWhiteSpace(savePath))
                                savePath = StoragePath;

                            int saved = reportService.ExportToCsv(savePath);
                            Console.WriteLine($"Звіт збережено: {Path.GetFullPath(savePath)} (записів: {saved}).");
                            Console.WriteLine(reportService.GetSummary());
                            break;

                        case "4":
                            Console.Write($"\nВведіть шлях до файлу (Enter = {StoragePath}): ");
                            string readPath = Console.ReadLine();
                            if (string.IsNullOrWhiteSpace(readPath))
                                readPath = StoragePath;

                            Console.WriteLine("\n--- ВМІСТ ЗВІТУ ---");
                            foreach (var line in reportService.ReadReport(readPath))
                            {
                                Console.WriteLine(line);
                            }

                            string verifyMessage;
                            reportService.Verify(readPath, out verifyMessage);
                            Console.WriteLine(verifyMessage);
                            break;

                        case "5":
                            // Жодних try/catch для очікуваних помилок: усе обробляється через Result
                            Console.Write("\nВведіть ID читача: ");
                            var readerIdResult = ParseInt(Console.ReadLine());

                            Console.Write("Введіть ID матеріалу (книги/журналу): ");
                            var itemIdResult = ParseInt(Console.ReadLine());

                            if (readerIdResult.IsFailure)
                            {
                                Console.WriteLine($"Не вдалося: ID читача — {readerIdResult.Error}");
                                break;
                            }
                            if (itemIdResult.IsFailure)
                            {
                                Console.WriteLine($"Не вдалося: ID матеріалу — {itemIdResult.Error}");
                                break;
                            }

                            var borrowResult = service.TryBorrowItem(readerIdResult.Value, itemIdResult.Value);
                            if (borrowResult.IsSuccess)
                            {
                                Console.WriteLine("Успіх! Матеріал видано.");
                                AutoSave(reportService);
                            }
                            else
                                Console.WriteLine($"Не вдалося: {borrowResult.Error}");
                            break;

                        case "6":
                            RunDemo();
                            break;

                        case "0":
                            return;

                        default:
                            Console.WriteLine("Невірний вибір. Спробуйте ще раз.");
                            break;
                    }
                }
                catch (FormatException)
                {
                    Console.WriteLine("ПОМИЛКА: Введіть коректне число!");
                }
                catch (ReportException ex)
                {
                    Console.WriteLine($"ПОМИЛКА ФАЙЛУ: {ex.Message}");
                }
                catch (DomainException ex)
                {
                    Console.WriteLine($"ПОМИЛКА ПРЕДМЕТНОЇ ОБЛАСТІ ({ex.GetType().Name}): {ex.Message}");
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"ПОМИЛКА БІЗНЕС-ЛОГІКИ: {ex.Message}");
                }
            }
        }

        // Автоматично оновлює файл з інформацією про те, хто що взяв
        static void AutoSave(ReportService reportService)
        {
            try
            {
                reportService.ExportToCsv(StoragePath);
                Console.WriteLine($"Дані збережено у файл: {StoragePath}");
            }
            catch (ReportException ex)
            {
                Console.WriteLine($"УВАГА: не вдалося зберегти дані у файл: {ex.Message}");
            }
        }

        // Безпечний парсинг числа: повертає Result замість FormatException
        static Result<int> ParseInt(string input)
        {
            if (int.TryParse(input, out int value))
                return Result<int>.Success(value);
            return Result<int>.Failure("Введіть коректне ціле число.");
        }

        // 6. ДЕМОНСТРАЦІЙНИЙ СЦЕНАРІЙ (ПР №3)

        static void RunDemo()
        {
            Console.WriteLine("\n===== ДЕМОНСТРАЦІЙНИЙ СЦЕНАРІЙ =====");

            // Окремий сервіс, щоб демонстрація не змінювала дані основного меню
            var service = new LibraryService();
            var reports = new ReportService(service);

            var reader = new Reader { Name = "Леся Українка" };
            service.AddReader(reader);
            var book = new Book("Лісова пісня", "Леся Українка", 200);
            var magazine = new Magazine("National Geographic", 5);
            service.AddItem(book);
            service.AddItem(magazine);

            Console.WriteLine("\n--- ЧАСТИНА 1. Коректна ситуація ---");
            Step("1.1 Коректна видача книги", () =>
            {
                service.BorrowItem(reader.Id, book.Id);
                Console.WriteLine("  Успіх! Книгу видано.");
            });

            Console.WriteLine("\n--- ЧАСТИНА 2. Виняток як помилка виконання (try/catch) ---");
            Step("2.1 Книга з від'ємною кількістю сторінок", () =>
                new Book("Тест", "Автор", -5));
            Step("2.2 Журнал з порожньою назвою", () =>
                new Magazine("   ", 1));
            Step("2.3 Повторна видача вже виданої книги", () =>
                service.BorrowItem(reader.Id, book.Id));
            Step("2.4 Видача неіснуючому читачу", () =>
                service.BorrowItem(999, magazine.Id));
            Step("2.5 Видача неіснуючого матеріалу", () =>
                service.BorrowItem(reader.Id, 999));
            Step("2.6 Збереження звіту у неіснуючу директорію (технічна помилка)", () =>
                reports.ExportToCsv(Path.Combine("no_such_dir", "report.csv")));

            Console.WriteLine("\n--- ЧАСТИНА 3. Result<T>: очікувана помилка без винятку ---");
            Step("3.1 TryBorrowItem: коректна видача журналу", () =>
                PrintResult(service.TryBorrowItem(reader.Id, magazine.Id), l => $"створено видачу Id={l.Id}"));
            Step("3.2 TryBorrowItem: повторна видача того ж журналу", () =>
                PrintResult(service.TryBorrowItem(reader.Id, magazine.Id), l => $"створено видачу Id={l.Id}"));
            Step("3.3 TryBorrowItem: неіснуючий читач", () =>
                PrintResult(service.TryBorrowItem(999, magazine.Id), l => $"створено видачу Id={l.Id}"));
            Step("3.4 TryAddBook: коректні дані", () =>
                PrintResult(service.TryAddBook("Захар Беркут", "Іван Франко", 250), b => b.GetInfo()));
            Step("3.5 TryAddBook: порожній автор", () =>
                PrintResult(service.TryAddBook("Без автора", "", 100), b => b.GetInfo()));
            Step("3.6 ParseInt: введено \"abc\"", () =>
                PrintResult(ParseInt("abc"), v => v.ToString()));

            Console.WriteLine("\n--- ПІДСУМОК ---");
            Console.WriteLine(reports.GetSummary());
            Console.WriteLine("Різниця: винятки — для непередбачених/технічних збоїв і порушень правил,");
            Console.WriteLine("Result<T> — коли помилка очікувана і програма просто повідомляє про неї.");
        }

        // Виконує крок демонстрації з обробкою помилок та блоком finally
        static void Step(string title, Action action)
        {
            Console.WriteLine($"\n>>> {title}");
            try
            {
                action();
            }
            catch (DomainException ex)
            {
                Console.WriteLine($"  ВИНЯТОК {ex.GetType().Name}: {ex.Message}");
            }
            catch (ReportException ex)
            {
                Console.WriteLine($"  ВИНЯТОК {ex.GetType().Name}: {ex.Message}");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"  НЕОЧІКУВАНА ПОМИЛКА: {ex.Message}");
            }
            finally
            {
                Console.WriteLine("  (крок завершено)");
            }
        }

        static void PrintResult<T>(Result<T> result, Func<T, string> describeSuccess)
        {
            if (result.IsSuccess)
                Console.WriteLine($"  Result: УСПІХ -> {describeSuccess(result.Value)}");
            else
                Console.WriteLine($"  Result: ПОМИЛКА (без винятку) -> {result.Error}");
        }
    }
}
