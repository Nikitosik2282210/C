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


    // 3.1 АРГУМЕНТИ ПОДІЙ (ПР №4)

    public class ItemAddedEventArgs : EventArgs
    {
        public LibraryItem Item { get; }

        public ItemAddedEventArgs(LibraryItem item)
        {
            Item = item;
        }
    }

    public class ItemBorrowedEventArgs : EventArgs
    {
        public LibraryItem Item { get; }
        public Reader Reader { get; }
        public Loan Loan { get; }

        public ItemBorrowedEventArgs(LibraryItem item, Reader reader, Loan loan)
        {
            Item = item;
            Reader = reader;
            Loan = loan;
        }
    }


    public class ReaderAddedEventArgs : EventArgs
    {
        public Reader Reader { get; }

        public ReaderAddedEventArgs(Reader reader)
        {
            Reader = reader;
        }
    }

    // Порушення правила предметної області (наприклад, видача вже виданого матеріалу)
    public class RuleViolatedEventArgs : EventArgs
    {
        public string Operation { get; }
        public DomainException Exception { get; }

        public RuleViolatedEventArgs(string operation, DomainException exception)
        {
            Operation = operation;
            Exception = exception;
        }
    }


    // 4. СЕРВІСНИЙ ШАР ТА ГОЛОВНА ПРОГРАМА

    public class LibraryService
    {
        private readonly Repository<LibraryItem> _itemRepo = new Repository<LibraryItem>();
        private readonly Repository<Reader> _readerRepo = new Repository<Reader>();
        private readonly Repository<Loan> _loanRepo = new Repository<Loan>();

        // Події (publisher): сервіс лише повідомляє про зміни, а хто на них реагує — йому невідомо
        public event EventHandler<ItemAddedEventArgs> ItemAdded;
        public event EventHandler<ItemBorrowedEventArgs> ItemBorrowed;
        public event EventHandler<ReaderAddedEventArgs> ReaderAdded;
        public event EventHandler<RuleViolatedEventArgs> RuleViolated;

        // Делегат для помилок підписників (за потреби задається ззовні)
        public Action<Exception> SubscriberErrorHandler { get; set; }

        public void AddItem(LibraryItem item)
        {
            _itemRepo.Add(item);
            RaiseEvent(ItemAdded, new ItemAddedEventArgs(item));
        }

        // Генерує подію про порушення правила і повертає виняток, який потім кидається
        private DomainException ReportViolation(string operation, DomainException exception)
        {
            RaiseEvent(RuleViolated, new RuleViolatedEventArgs(operation, exception));
            return exception;
        }

        // Викликає підписників по одному: помилка одного не блокує решту і не ламає основну операцію
        private void RaiseEvent<T>(EventHandler<T> handler, T args) where T : EventArgs
        {
            if (handler == null)
                return;

            foreach (EventHandler<T> subscriber in handler.GetInvocationList())
            {
                try
                {
                    subscriber(this, args);
                }
                catch (Exception ex)
                {
                    SubscriberErrorHandler?.Invoke(ex);
                }
            }
        }

        public void AddReader(Reader reader)
        {
            _readerRepo.Add(reader);
            RaiseEvent(ReaderAdded, new ReaderAddedEventArgs(reader));
        }

        // Доступ до даних для модуля звітності
        public List<LibraryItem> GetAllItems() => _itemRepo.GetAll();
        public List<Reader> GetAllReaders() => _readerRepo.GetAll();
        public List<Loan> GetAllLoans() => _loanRepo.GetAll();

        public List<LibraryItem> GetAllAvailableItems()
        {
            return _itemRepo.GetAll().Where(i => i.IsAvailable).ToList();
        }

        // Делегати (ПР №4): поведінка передається параметром
        // Predicate — критерій пошуку (фільтрації)
        public List<LibraryItem> FindItems(Predicate<LibraryItem> predicate)
        {
            return _itemRepo.GetAll().FindAll(predicate);
        }

        // Func — користувацький ключ сортування
        public List<LibraryItem> GetSortedItems<TKey>(Func<LibraryItem, TKey> keySelector)
        {
            return _itemRepo.GetAll().OrderBy(keySelector).ToList();
        }

        // Action — довільна дія над кожним матеріалом
        public void ForEachItem(Action<LibraryItem> action)
        {
            foreach (var item in _itemRepo.GetAll())
            {
                action(item);
            }
        }

        // Підхід 1: виняток як помилка виконання (кидає DomainException)
        public Loan BorrowItem(int readerId, int itemId)
        {
            var reader = _readerRepo.GetById(readerId);
            var item = _itemRepo.GetById(itemId);

            if (reader == null)
                throw ReportViolation("Видача матеріалу", new EntityNotFoundException("Читача", readerId));
            if (item == null)
                throw ReportViolation("Видача матеріалу", new EntityNotFoundException("Матеріал", itemId));

            if (!item.IsAvailable)
                throw ReportViolation("Видача матеріалу", new ItemNotAvailableException(itemId));

            item.IsAvailable = false;
            var loan = new Loan
            {
                ItemId = item.Id,
                ReaderId = reader.Id,
                IssueDate = DateTime.Now
            };
            _loanRepo.Add(loan);
            RaiseEvent(ItemBorrowed, new ItemBorrowedEventArgs(item, reader, loan));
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

    // 6. ЛОГУВАННЯ ТА ЦЕНТРАЛІЗОВАНА ОБРОБКА ПОМИЛОК (ЛР №3)

    // Журнал подій: запис у текстовий лог-файл (часова позначка, рівень, тип помилки, повідомлення, текст винятку)
    public class Logger
    {
        private readonly string _path;
        private readonly object _sync = new object();

        public string FilePath => _path;

        public Logger(string path)
        {
            _path = path;
        }

        public void Info(string message) => Write("INFO", message);

        public void Warning(string message) => Write("WARNING", message);

        // Записує виняток: порушення бізнес-правил — WARNING, технічні й неочікувані збої — ERROR
        public void Error(string operation, Exception ex)
        {
            string level = ex is DomainException ? "WARNING" : "ERROR";
            string details = ex.ToString().Replace(Environment.NewLine, Environment.NewLine + "    ");

            Write(level,
                $"Операція: {operation} | Тип: {ex.GetType().Name} | Повідомлення: {ex.Message}"
                + Environment.NewLine + "    Виняток: " + details);
        }

        // Повертає останні записи журналу (лише перші рядки записів, без стеку викликів)
        public List<string> ReadLast(int count)
        {
            try
            {
                if (!File.Exists(_path))
                    return new List<string>();

                var records = File.ReadAllLines(_path, Encoding.UTF8)
                    .Where(l => l.Length > 0 && char.IsDigit(l[0]))
                    .ToList();

                return records.Skip(Math.Max(0, records.Count - count)).ToList();
            }
            catch (Exception ex)
            {
                Console.WriteLine($"УВАГА: не вдалося прочитати журнал: {ex.Message}");
                return new List<string>();
            }
        }

        // Сам логер ніколи не «валить» програму: якщо запис неможливий — лише попередження в консолі
        private void Write(string level, string message)
        {
            string record = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} [{level}] {message}";

            try
            {
                lock (_sync)
                {
                    string directory = Path.GetDirectoryName(Path.GetFullPath(_path));
                    if (!string.IsNullOrEmpty(directory))
                        Directory.CreateDirectory(directory);

                    File.AppendAllText(_path, record + Environment.NewLine, new UTF8Encoding(true));
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"УВАГА: не вдалося записати у журнал: {ex.Message}");
            }
        }
    }

    // Централізований обробник помилок: єдина точка безпечного запуску критичних операцій
    public class SafeExecutor
    {
        private readonly Logger _logger;

        public SafeExecutor(Logger logger)
        {
            _logger = logger;
        }

        // Виконує операцію, перехоплює будь-який виняток, пише його в журнал і повідомляє користувача.
        // Повертає true, якщо операція виконана без помилок.
        public bool Execute(string operation, Action action)
        {
            _logger.Info($"Початок операції: {operation}");

            try
            {
                action();
                _logger.Info($"Операцію виконано успішно: {operation}");
                return true;
            }
            catch (Exception ex)
            {
                _logger.Error(operation, ex);
                Console.WriteLine(GetUserMessage(ex));
                return false;
            }
        }

        private static string GetUserMessage(Exception ex)
        {
            if (ex is FormatException)
                return "ПОМИЛКА: Введіть коректне число!";
            if (ex is ReportException)
                return $"ПОМИЛКА ФАЙЛУ: {ex.Message}";
            if (ex is DomainException)
                return $"ПОМИЛКА ПРЕДМЕТНОЇ ОБЛАСТІ ({ex.GetType().Name}): {ex.Message}";

            return $"НЕОЧІКУВАНА ПОМИЛКА: {ex.Message}";
        }
    }

    // 7. ПІДПИСНИКИ ПОДІЙ (ЛР №4)
    // Підписники незалежні один від одного і реагують на ті самі події по-різному.
    // Вони знають про LibraryService, але LibraryService про них — ні (слабка зв'язаність).

    // Підписник 1: формує повідомлення для користувача
    public class NotificationSubscriber
    {
        private readonly LibraryService _service;
        private readonly Action<string> _output;

        public NotificationSubscriber(LibraryService service, Action<string> output)
        {
            _service = service;
            _output = output;

            _service.ItemAdded += OnItemAdded;
            _service.ReaderAdded += OnReaderAdded;
            _service.ItemBorrowed += OnItemBorrowed;
            _service.RuleViolated += OnRuleViolated;
        }

        // Відписка від усіх подій
        public void Detach()
        {
            _service.ItemAdded -= OnItemAdded;
            _service.ReaderAdded -= OnReaderAdded;
            _service.ItemBorrowed -= OnItemBorrowed;
            _service.RuleViolated -= OnRuleViolated;
        }

        private void OnItemAdded(object sender, ItemAddedEventArgs e)
        {
            _output($"[Повідомлення] До фонду додано: '{e.Item.Title}' (ID {e.Item.Id}).");
        }

        private void OnReaderAdded(object sender, ReaderAddedEventArgs e)
        {
            _output($"[Повідомлення] Зареєстровано читача: {e.Reader.Name} (ID {e.Reader.Id}).");
        }

        private void OnItemBorrowed(object sender, ItemBorrowedEventArgs e)
        {
            _output($"[Повідомлення] Читачу {e.Reader.Name} видано '{e.Item.Title}'.");
        }

        private void OnRuleViolated(object sender, RuleViolatedEventArgs e)
        {
            _output($"[Увага] Операцію \"{e.Operation}\" відхилено: {e.Exception.Message}");
        }
    }

    // Підписник 2: журнал подій предметної області (окремий файл)
    public class JournalSubscriber
    {
        private readonly Logger _journal;

        public JournalSubscriber(Logger journal, LibraryService service)
        {
            _journal = journal;

            service.ItemAdded += OnItemAdded;
            service.ReaderAdded += OnReaderAdded;
            service.ItemBorrowed += OnItemBorrowed;
            service.RuleViolated += OnRuleViolated;
        }

        private void OnItemAdded(object sender, ItemAddedEventArgs e)
        {
            _journal.Info($"ItemAdded | матеріал ID {e.Item.Id} '{e.Item.Title}'");
        }

        private void OnReaderAdded(object sender, ReaderAddedEventArgs e)
        {
            _journal.Info($"ReaderAdded | читач ID {e.Reader.Id} '{e.Reader.Name}'");
        }

        private void OnItemBorrowed(object sender, ItemBorrowedEventArgs e)
        {
            _journal.Info($"ItemBorrowed | матеріал ID {e.Item.Id} видано читачу '{e.Reader.Name}' (ID {e.Reader.Id})");
        }

        private void OnRuleViolated(object sender, RuleViolatedEventArgs e)
        {
            _journal.Warning($"RuleViolated | {e.Operation}: {e.Exception.GetType().Name} — {e.Exception.Message}");
        }
    }

    // Підписник 3: статистичний підрахунок
    public class StatisticsSubscriber
    {
        public int AddedCount { get; private set; }
        public int ReadersCount { get; private set; }
        public int BorrowedCount { get; private set; }
        public int ViolationsCount { get; private set; }

        public StatisticsSubscriber(LibraryService service)
        {
            service.ItemAdded += (sender, e) => AddedCount++;
            service.ReaderAdded += (sender, e) => ReadersCount++;
            service.ItemBorrowed += (sender, e) => BorrowedCount++;
            service.RuleViolated += (sender, e) => ViolationsCount++;
        }

        public string GetSummary()
        {
            return $"Додано матеріалів: {AddedCount}, читачів: {ReadersCount}, " +
                   $"видано: {BorrowedCount}, відхилено операцій: {ViolationsCount}";
        }
    }

    class Program
    {
        // Папка та файли, де зберігається інформація про те, хто що взяв, і журнал подій
        const string StorageFolder = @"C:\Users\Lenovo\Documents\C#";
        static readonly string StoragePath = Path.Combine(StorageFolder, "report.csv");
        static readonly string LogPath = Path.Combine(StorageFolder, "log.txt");
        static readonly string EventsJournalPath = Path.Combine(StorageFolder, "events.txt");

        static readonly Logger Log = new Logger(LogPath);
        static readonly Logger EventsJournal = new Logger(EventsJournalPath);
        static readonly SafeExecutor Executor = new SafeExecutor(Log);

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

            // Підписуємо незалежні компоненти на події сервісу
            service.SubscriberErrorHandler = ex => Log.Error("Підписник події", ex);
            var notifications = new NotificationSubscriber(service, Console.WriteLine);
            var journalSubscriber = new JournalSubscriber(EventsJournal, service);
            var statistics = new StatisticsSubscriber(service);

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

            Log.Info("Програму запущено.");
            Console.WriteLine($"Журнал подій: {LogPath}");

            while (true)
            {
                Console.WriteLine("\n=== МЕНЮ БІБЛІОТЕКИ (ЛР №4) ===");
                Console.WriteLine("1. Показати всі доступні матеріали");
                Console.WriteLine("2. Оформити видачу матеріалу читачу");
                Console.WriteLine("3. Зберегти звіт у файл (CSV)");
                Console.WriteLine("4. Прочитати та перевірити збережений звіт");
                Console.WriteLine("5. Демонстраційний сценарій");
                Console.WriteLine("6. Переглянути журнал подій");
                Console.WriteLine("7. Пошук матеріалів за назвою (Predicate)");
                Console.WriteLine("8. Сортування матеріалів (Func)");
                Console.WriteLine("9. Статистика подій (підписник)");
                Console.WriteLine("10. Демонстраційний сценарій ЛР №4 (події)");
                Console.WriteLine("11. Переглянути журнал подій предметної області");
                Console.WriteLine("0. Вийти");
                Console.Write("Ваш вибір: ");

                string choice = Console.ReadLine();

                // Усі критичні операції запускаються через єдину точку — Executor.Execute
                switch (choice)
                {
                    case "1":
                        Executor.Execute("Перегляд доступних матеріалів", () =>
                        {
                            var availableItems = service.GetAllAvailableItems();
                            Console.WriteLine("\n--- ДОСТУПНІ МАТЕРІАЛИ ---");
                            foreach (var item in availableItems)
                            {
                                Console.WriteLine(item.GetInfo());
                            }
                        });
                        break;

                    case "2":
                        Executor.Execute("Видача матеріалу", () =>
                        {
                            Console.Write("\nВведіть ID читача: ");
                            int readerId = int.Parse(Console.ReadLine());

                            Console.Write("Введіть ID матеріалу (книги/журналу): ");
                            int itemId = int.Parse(Console.ReadLine());

                            var loan = service.BorrowItem(readerId, itemId);
                            Log.Info($"Видано матеріал ID {loan.ItemId} читачу ID {loan.ReaderId}.");
                            AutoSave(reportService);
                        });
                        break;

                    case "3":
                        Executor.Execute("Збереження звіту у файл", () =>
                        {
                            Console.Write($"\nВведіть шлях до файлу (Enter = {StoragePath}): ");
                            string savePath = Console.ReadLine();
                            if (string.IsNullOrWhiteSpace(savePath))
                                savePath = StoragePath;

                            int saved = reportService.ExportToCsv(savePath);
                            Console.WriteLine($"Звіт збережено: {Path.GetFullPath(savePath)} (записів: {saved}).");
                            Console.WriteLine(reportService.GetSummary());
                            Log.Info($"Звіт збережено: {Path.GetFullPath(savePath)} (записів: {saved}).");
                        });
                        break;

                    case "4":
                        Executor.Execute("Читання та перевірка звіту", () =>
                        {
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
                            bool isValid = reportService.Verify(readPath, out verifyMessage);
                            Console.WriteLine(verifyMessage);
                            if (!isValid)
                                Log.Warning($"Перевірка звіту: {verifyMessage}");
                        });
                        break;

                    case "5":
                        RunDemo();
                        break;

                    case "6":
                        ShowLog(30);
                        break;

                    case "7":
                        Executor.Execute("Пошук матеріалів за назвою (Predicate)", () =>
                        {
                            Console.Write("\nВведіть частину назви: ");
                            string query = Console.ReadLine() ?? "";

                            // Критерій пошуку передається у вигляді лямбда-виразу
                            var found = service.FindItems(i => i.Title.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0);
                            PrintItems($"Знайдено за запитом \"{query}\"", found);
                        });
                        break;

                    case "8":
                        Executor.Execute("Сортування матеріалів (Func)", () =>
                        {
                            Console.WriteLine("\nСортувати: 1 - за назвою, 2 - за довжиною назви, 3 - за ID");
                            Console.Write("Ваш вибір: ");
                            string sortChoice = Console.ReadLine();

                            List<LibraryItem> sorted;
                            if (sortChoice == "1")
                                sorted = service.GetSortedItems(i => i.Title);
                            else if (sortChoice == "2")
                                sorted = service.GetSortedItems(i => i.Title.Length);
                            else if (sortChoice == "3")
                                sorted = service.GetSortedItems(i => i.Id);
                            else
                                throw new ValidationException("Варіант сортування", "Невідомий варіант сортування.");

                            PrintItems("Відсортований список", sorted);
                        });
                        break;

                    case "9":
                        Executor.Execute("Перегляд статистики подій", () =>
                        {
                            Console.WriteLine("\n--- СТАТИСТИКА ПОДІЙ ---");
                            Console.WriteLine(statistics.GetSummary());
                        });
                        break;

                    case "10":
                        RunEventsDemo();
                        break;

                    case "11":
                        ShowEventJournal(30);
                        break;

                    case "0":
                        Log.Info("Програму завершено.");
                        return;

                    default:
                        Console.WriteLine("Невірний вибір. Спробуйте ще раз.");
                        break;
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
                // Помилка збереження не скасовує видачу, але фіксується в журналі
                Log.Error("Автозбереження звіту", ex);
                Console.WriteLine($"УВАГА: не вдалося зберегти дані у файл: {ex.Message}");
            }
        }

        // Показує останні записи журналу (повний текст винятків — у лог-файлі)
        static void ShowLog(int count)
        {
            Console.WriteLine($"\n--- ЖУРНАЛ ПОДІЙ ({LogPath}) ---");
            var records = Log.ReadLast(count);

            if (records.Count == 0)
            {
                Console.WriteLine("Журнал порожній або недоступний.");
                return;
            }

            foreach (var record in records)
            {
                Console.WriteLine(record);
            }
            Console.WriteLine("(повний текст винятків дивіться у файлі журналу)");
        }

        // 7. ДЕМОНСТРАЦІЙНИЙ СЦЕНАРІЙ (ЛР №3)

        static void RunDemo()
        {
            Console.WriteLine("\n===== ДЕМОНСТРАЦІЙНИЙ СЦЕНАРІЙ =====");
            Log.Info("Запуск демонстраційного сценарію.");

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

            Console.WriteLine("\n--- ЧАСТИНА 2. Помилки, перехоплені централізованим обробником ---");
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
            Step("2.7 Некоректне введення числа (FormatException)", () =>
                int.Parse("abc"));

            Console.WriteLine("\n--- ЧАСТИНА 3. Система продовжує роботу після помилок ---");
            var extraMagazine = new Magazine("Time", 7);
            service.AddItem(extraMagazine);
            Step("3.1 Видача нового журналу після помилок", () =>
            {
                service.BorrowItem(reader.Id, extraMagazine.Id);
                Console.WriteLine("  Успіх! Журнал видано.");
            });
            Step("3.2 Збереження звіту у папку даних", () =>
            {
                string demoPath = Path.Combine(StorageFolder, "demo_report.csv");
                int saved = reports.ExportToCsv(demoPath);
                Console.WriteLine($"  Звіт збережено: {demoPath} (записів: {saved}).");
            });

            Console.WriteLine("\n--- ПІДСУМОК ---");
            Console.WriteLine(reports.GetSummary());
            Console.WriteLine("Усі помилки перехоплено, програма продовжила роботу.");
            Log.Info("Демонстраційний сценарій завершено.");

            ShowLog(25);
        }

        // Показує останні записи журналу подій предметної області
        static void ShowEventJournal(int count)
        {
            Console.WriteLine($"\n--- ЖУРНАЛ ПОДІЙ ПРЕДМЕТНОЇ ОБЛАСТІ ({EventsJournalPath}) ---");
            var records = EventsJournal.ReadLast(count);

            if (records.Count == 0)
            {
                Console.WriteLine("Журнал подій порожній або недоступний.");
                return;
            }

            foreach (var record in records)
            {
                Console.WriteLine(record);
            }
        }

        static void PrintItems(string caption, List<LibraryItem> items)
        {
            Console.WriteLine($"\n--- {caption} ---");
            if (items.Count == 0)
            {
                Console.WriteLine("  Нічого не знайдено.");
                return;
            }

            foreach (var item in items)
            {
                Console.WriteLine("  " + item.GetInfo());
            }
        }

        // 8. ДЕМОНСТРАЦІЙНИЙ СЦЕНАРІЙ (ЛР №4)

        static void RunEventsDemo()
        {
            Console.WriteLine("\n===== ДЕМОНСТРАЦІЙНИЙ СЦЕНАРІЙ ЛР №4 =====");
            Log.Info("Запуск демонстраційного сценарію ЛР №4.");

            // Окремий сервіс: підписники підключаються ззовні, сервіс про них нічого не знає
            var service = new LibraryService();
            service.SubscriberErrorHandler = ex =>
            {
                Console.WriteLine($"  [помилку підписника перехоплено] {ex.Message}");
                Log.Error("Підписник події", ex);
            };
            var notifications = new NotificationSubscriber(service, message => Console.WriteLine("  " + message));
            var journalSubscriber = new JournalSubscriber(EventsJournal, service);
            var statistics = new StatisticsSubscriber(service);

            var reader = new Reader { Name = "Леся Українка" };
            var secondReader = new Reader { Name = "Іван Франко" };
            var book = new Book("Лісова пісня", "Леся Українка", 200);
            var secondBook = new Book("Захар Беркут", "Іван Франко", 250);
            var magazine = new Magazine("National Geographic", 5);

            Console.WriteLine("\n--- ЧАСТИНА 1. Створення сутностей (події ReaderAdded, ItemAdded) ---");
            Step("1.1 Реєстрація двох читачів", () =>
            {
                service.AddReader(reader);
                service.AddReader(secondReader);
            });
            Step("1.2 Додавання трьох матеріалів", () =>
            {
                service.AddItem(book);
                service.AddItem(secondBook);
                service.AddItem(magazine);
            });

            Console.WriteLine("\n--- ЧАСТИНА 2. Виконання операції (подія ItemBorrowed) ---");
            Step("2.1 Видача книги читачу", () =>
                service.BorrowItem(reader.Id, book.Id));

            Console.WriteLine("\n--- ЧАСТИНА 3. Порушення правил (подія RuleViolated) ---");
            Step("3.1 Повторна видача вже виданої книги", () =>
                service.BorrowItem(secondReader.Id, book.Id));
            Step("3.2 Видача неіснуючому читачу", () =>
                service.BorrowItem(999, magazine.Id));
            Step("3.3 Видача неіснуючого матеріалу", () =>
                service.BorrowItem(reader.Id, 999));
            Step("3.4 Безпечний метод TryBorrowItem теж генерує подію порушення", () =>
            {
                var result = service.TryBorrowItem(secondReader.Id, book.Id);
                Console.WriteLine(result.IsSuccess ? "  Result: УСПІХ" : $"  Result: ПОМИЛКА -> {result.Error}");
            });

            Console.WriteLine("\n--- ЧАСТИНА 4. Незалежність підписників ---");
            EventHandler<ItemBorrowedEventArgs> faulty = (s, e) =>
                throw new InvalidOperationException("збій у підписнику");
            service.ItemBorrowed += faulty;
            Step("4.1 Один підписник кидає виняток — решта все одно отримують подію", () =>
                service.BorrowItem(secondReader.Id, magazine.Id));
            service.ItemBorrowed -= faulty;

            notifications.Detach();
            Step("4.2 Відписка NotificationSubscriber: повідомлень немає, журнал і статистика працюють", () =>
                service.BorrowItem(reader.Id, secondBook.Id));

            Console.WriteLine("\n--- ПІДСУМОК ---");
            Console.WriteLine(statistics.GetSummary());
            Console.WriteLine("Три підписники (повідомлення, журнал, статистика) працюють незалежно,");
            Console.WriteLine("а LibraryService про жоден із них нічого не знає.");
            Log.Info("Демонстраційний сценарій ЛР №4 завершено.");

            ShowEventJournal(15);
        }

        // Запускає крок демонстрації через централізований обробник
        static void Step(string title, Action action)
        {
            Console.WriteLine($"\n>>> {title}");
            Executor.Execute(title, action);
        }
    }
}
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


    // 3.1 АРГУМЕНТИ ПОДІЙ (ПР №4)

    public class ItemAddedEventArgs : EventArgs
    {
        public LibraryItem Item { get; }

        public ItemAddedEventArgs(LibraryItem item)
        {
            Item = item;
        }
    }

    public class ItemBorrowedEventArgs : EventArgs
    {
        public LibraryItem Item { get; }
        public Reader Reader { get; }
        public Loan Loan { get; }

        public ItemBorrowedEventArgs(LibraryItem item, Reader reader, Loan loan)
        {
            Item = item;
            Reader = reader;
            Loan = loan;
        }
    }


    public class ReaderAddedEventArgs : EventArgs
    {
        public Reader Reader { get; }

        public ReaderAddedEventArgs(Reader reader)
        {
            Reader = reader;
        }
    }

    // Порушення правила предметної області (наприклад, видача вже виданого матеріалу)
    public class RuleViolatedEventArgs : EventArgs
    {
        public string Operation { get; }
        public DomainException Exception { get; }

        public RuleViolatedEventArgs(string operation, DomainException exception)
        {
            Operation = operation;
            Exception = exception;
        }
    }


    // 4. СЕРВІСНИЙ ШАР ТА ГОЛОВНА ПРОГРАМА

    public class LibraryService
    {
        private readonly Repository<LibraryItem> _itemRepo = new Repository<LibraryItem>();
        private readonly Repository<Reader> _readerRepo = new Repository<Reader>();
        private readonly Repository<Loan> _loanRepo = new Repository<Loan>();

        // Події (publisher): сервіс лише повідомляє про зміни, а хто на них реагує — йому невідомо
        public event EventHandler<ItemAddedEventArgs> ItemAdded;
        public event EventHandler<ItemBorrowedEventArgs> ItemBorrowed;
        public event EventHandler<ReaderAddedEventArgs> ReaderAdded;
        public event EventHandler<RuleViolatedEventArgs> RuleViolated;

        // Делегат для помилок підписників (за потреби задається ззовні)
        public Action<Exception> SubscriberErrorHandler { get; set; }

        public void AddItem(LibraryItem item)
        {
            _itemRepo.Add(item);
            RaiseEvent(ItemAdded, new ItemAddedEventArgs(item));
        }

        // Генерує подію про порушення правила і повертає виняток, який потім кидається
        private DomainException ReportViolation(string operation, DomainException exception)
        {
            RaiseEvent(RuleViolated, new RuleViolatedEventArgs(operation, exception));
            return exception;
        }

        // Викликає підписників по одному: помилка одного не блокує решту і не ламає основну операцію
        private void RaiseEvent<T>(EventHandler<T> handler, T args) where T : EventArgs
        {
            if (handler == null)
                return;

            foreach (EventHandler<T> subscriber in handler.GetInvocationList())
            {
                try
                {
                    subscriber(this, args);
                }
                catch (Exception ex)
                {
                    SubscriberErrorHandler?.Invoke(ex);
                }
            }
        }

        public void AddReader(Reader reader)
        {
            _readerRepo.Add(reader);
            RaiseEvent(ReaderAdded, new ReaderAddedEventArgs(reader));
        }

        // Доступ до даних для модуля звітності
        public List<LibraryItem> GetAllItems() => _itemRepo.GetAll();
        public List<Reader> GetAllReaders() => _readerRepo.GetAll();
        public List<Loan> GetAllLoans() => _loanRepo.GetAll();

        public List<LibraryItem> GetAllAvailableItems()
        {
            return _itemRepo.GetAll().Where(i => i.IsAvailable).ToList();
        }

        // Делегати (ПР №4): поведінка передається параметром
        // Predicate — критерій пошуку (фільтрації)
        public List<LibraryItem> FindItems(Predicate<LibraryItem> predicate)
        {
            return _itemRepo.GetAll().FindAll(predicate);
        }

        // Func — користувацький ключ сортування
        public List<LibraryItem> GetSortedItems<TKey>(Func<LibraryItem, TKey> keySelector)
        {
            return _itemRepo.GetAll().OrderBy(keySelector).ToList();
        }

        // Action — довільна дія над кожним матеріалом
        public void ForEachItem(Action<LibraryItem> action)
        {
            foreach (var item in _itemRepo.GetAll())
            {
                action(item);
            }
        }

        // Підхід 1: виняток як помилка виконання (кидає DomainException)
        public Loan BorrowItem(int readerId, int itemId)
        {
            var reader = _readerRepo.GetById(readerId);
            var item = _itemRepo.GetById(itemId);

            if (reader == null)
                throw ReportViolation("Видача матеріалу", new EntityNotFoundException("Читача", readerId));
            if (item == null)
                throw ReportViolation("Видача матеріалу", new EntityNotFoundException("Матеріал", itemId));

            if (!item.IsAvailable)
                throw ReportViolation("Видача матеріалу", new ItemNotAvailableException(itemId));

            item.IsAvailable = false;
            var loan = new Loan
            {
                ItemId = item.Id,
                ReaderId = reader.Id,
                IssueDate = DateTime.Now
            };
            _loanRepo.Add(loan);
            RaiseEvent(ItemBorrowed, new ItemBorrowedEventArgs(item, reader, loan));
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

    // 6. ЛОГУВАННЯ ТА ЦЕНТРАЛІЗОВАНА ОБРОБКА ПОМИЛОК (ЛР №3)

    // Журнал подій: запис у текстовий лог-файл (часова позначка, рівень, тип помилки, повідомлення, текст винятку)
    public class Logger
    {
        private readonly string _path;
        private readonly object _sync = new object();

        public string FilePath => _path;

        public Logger(string path)
        {
            _path = path;
        }

        public void Info(string message) => Write("INFO", message);

        public void Warning(string message) => Write("WARNING", message);

        // Записує виняток: порушення бізнес-правил — WARNING, технічні й неочікувані збої — ERROR
        public void Error(string operation, Exception ex)
        {
            string level = ex is DomainException ? "WARNING" : "ERROR";
            string details = ex.ToString().Replace(Environment.NewLine, Environment.NewLine + "    ");

            Write(level,
                $"Операція: {operation} | Тип: {ex.GetType().Name} | Повідомлення: {ex.Message}"
                + Environment.NewLine + "    Виняток: " + details);
        }

        // Повертає останні записи журналу (лише перші рядки записів, без стеку викликів)
        public List<string> ReadLast(int count)
        {
            try
            {
                if (!File.Exists(_path))
                    return new List<string>();

                var records = File.ReadAllLines(_path, Encoding.UTF8)
                    .Where(l => l.Length > 0 && char.IsDigit(l[0]))
                    .ToList();

                return records.Skip(Math.Max(0, records.Count - count)).ToList();
            }
            catch (Exception ex)
            {
                Console.WriteLine($"УВАГА: не вдалося прочитати журнал: {ex.Message}");
                return new List<string>();
            }
        }

        // Сам логер ніколи не «валить» програму: якщо запис неможливий — лише попередження в консолі
        private void Write(string level, string message)
        {
            string record = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} [{level}] {message}";

            try
            {
                lock (_sync)
                {
                    string directory = Path.GetDirectoryName(Path.GetFullPath(_path));
                    if (!string.IsNullOrEmpty(directory))
                        Directory.CreateDirectory(directory);

                    File.AppendAllText(_path, record + Environment.NewLine, new UTF8Encoding(true));
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"УВАГА: не вдалося записати у журнал: {ex.Message}");
            }
        }
    }

    // Централізований обробник помилок: єдина точка безпечного запуску критичних операцій
    public class SafeExecutor
    {
        private readonly Logger _logger;

        public SafeExecutor(Logger logger)
        {
            _logger = logger;
        }

        // Виконує операцію, перехоплює будь-який виняток, пише його в журнал і повідомляє користувача.
        // Повертає true, якщо операція виконана без помилок.
        public bool Execute(string operation, Action action)
        {
            _logger.Info($"Початок операції: {operation}");

            try
            {
                action();
                _logger.Info($"Операцію виконано успішно: {operation}");
                return true;
            }
            catch (Exception ex)
            {
                _logger.Error(operation, ex);
                Console.WriteLine(GetUserMessage(ex));
                return false;
            }
        }

        private static string GetUserMessage(Exception ex)
        {
            if (ex is FormatException)
                return "ПОМИЛКА: Введіть коректне число!";
            if (ex is ReportException)
                return $"ПОМИЛКА ФАЙЛУ: {ex.Message}";
            if (ex is DomainException)
                return $"ПОМИЛКА ПРЕДМЕТНОЇ ОБЛАСТІ ({ex.GetType().Name}): {ex.Message}";

            return $"НЕОЧІКУВАНА ПОМИЛКА: {ex.Message}";
        }
    }

    // 7. ПІДПИСНИКИ ПОДІЙ (ЛР №4)
    // Підписники незалежні один від одного і реагують на ті самі події по-різному.
    // Вони знають про LibraryService, але LibraryService про них — ні (слабка зв'язаність).

    // Підписник 1: формує повідомлення для користувача
    public class NotificationSubscriber
    {
        private readonly LibraryService _service;
        private readonly Action<string> _output;

        public NotificationSubscriber(LibraryService service, Action<string> output)
        {
            _service = service;
            _output = output;

            _service.ItemAdded += OnItemAdded;
            _service.ReaderAdded += OnReaderAdded;
            _service.ItemBorrowed += OnItemBorrowed;
            _service.RuleViolated += OnRuleViolated;
        }

        // Відписка від усіх подій
        public void Detach()
        {
            _service.ItemAdded -= OnItemAdded;
            _service.ReaderAdded -= OnReaderAdded;
            _service.ItemBorrowed -= OnItemBorrowed;
            _service.RuleViolated -= OnRuleViolated;
        }

        private void OnItemAdded(object sender, ItemAddedEventArgs e)
        {
            _output($"[Повідомлення] До фонду додано: '{e.Item.Title}' (ID {e.Item.Id}).");
        }

        private void OnReaderAdded(object sender, ReaderAddedEventArgs e)
        {
            _output($"[Повідомлення] Зареєстровано читача: {e.Reader.Name} (ID {e.Reader.Id}).");
        }

        private void OnItemBorrowed(object sender, ItemBorrowedEventArgs e)
        {
            _output($"[Повідомлення] Читачу {e.Reader.Name} видано '{e.Item.Title}'.");
        }

        private void OnRuleViolated(object sender, RuleViolatedEventArgs e)
        {
            _output($"[Увага] Операцію \"{e.Operation}\" відхилено: {e.Exception.Message}");
        }
    }

    // Підписник 2: журнал подій предметної області (окремий файл)
    public class JournalSubscriber
    {
        private readonly Logger _journal;

        public JournalSubscriber(Logger journal, LibraryService service)
        {
            _journal = journal;

            service.ItemAdded += OnItemAdded;
            service.ReaderAdded += OnReaderAdded;
            service.ItemBorrowed += OnItemBorrowed;
            service.RuleViolated += OnRuleViolated;
        }

        private void OnItemAdded(object sender, ItemAddedEventArgs e)
        {
            _journal.Info($"ItemAdded | матеріал ID {e.Item.Id} '{e.Item.Title}'");
        }

        private void OnReaderAdded(object sender, ReaderAddedEventArgs e)
        {
            _journal.Info($"ReaderAdded | читач ID {e.Reader.Id} '{e.Reader.Name}'");
        }

        private void OnItemBorrowed(object sender, ItemBorrowedEventArgs e)
        {
            _journal.Info($"ItemBorrowed | матеріал ID {e.Item.Id} видано читачу '{e.Reader.Name}' (ID {e.Reader.Id})");
        }

        private void OnRuleViolated(object sender, RuleViolatedEventArgs e)
        {
            _journal.Warning($"RuleViolated | {e.Operation}: {e.Exception.GetType().Name} — {e.Exception.Message}");
        }
    }

    // Підписник 3: статистичний підрахунок
    public class StatisticsSubscriber
    {
        public int AddedCount { get; private set; }
        public int ReadersCount { get; private set; }
        public int BorrowedCount { get; private set; }
        public int ViolationsCount { get; private set; }

        public StatisticsSubscriber(LibraryService service)
        {
            service.ItemAdded += (sender, e) => AddedCount++;
            service.ReaderAdded += (sender, e) => ReadersCount++;
            service.ItemBorrowed += (sender, e) => BorrowedCount++;
            service.RuleViolated += (sender, e) => ViolationsCount++;
        }

        public string GetSummary()
        {
            return $"Додано матеріалів: {AddedCount}, читачів: {ReadersCount}, " +
                   $"видано: {BorrowedCount}, відхилено операцій: {ViolationsCount}";
        }
    }

    class Program
    {
        // Папка та файли, де зберігається інформація про те, хто що взяв, і журнал подій
        const string StorageFolder = @"C:\Users\Lenovo\Documents\C#";
        static readonly string StoragePath = Path.Combine(StorageFolder, "report.csv");
        static readonly string LogPath = Path.Combine(StorageFolder, "log.txt");
        static readonly string EventsJournalPath = Path.Combine(StorageFolder, "events.txt");

        static readonly Logger Log = new Logger(LogPath);
        static readonly Logger EventsJournal = new Logger(EventsJournalPath);
        static readonly SafeExecutor Executor = new SafeExecutor(Log);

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

            // Підписуємо незалежні компоненти на події сервісу
            service.SubscriberErrorHandler = ex => Log.Error("Підписник події", ex);
            var notifications = new NotificationSubscriber(service, Console.WriteLine);
            var journalSubscriber = new JournalSubscriber(EventsJournal, service);
            var statistics = new StatisticsSubscriber(service);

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

            Log.Info("Програму запущено.");
            Console.WriteLine($"Журнал подій: {LogPath}");

            while (true)
            {
                Console.WriteLine("\n=== МЕНЮ БІБЛІОТЕКИ (ЛР №4) ===");
                Console.WriteLine("1. Показати всі доступні матеріали");
                Console.WriteLine("2. Оформити видачу матеріалу читачу");
                Console.WriteLine("3. Зберегти звіт у файл (CSV)");
                Console.WriteLine("4. Прочитати та перевірити збережений звіт");
                Console.WriteLine("5. Демонстраційний сценарій");
                Console.WriteLine("6. Переглянути журнал подій");
                Console.WriteLine("7. Пошук матеріалів за назвою (Predicate)");
                Console.WriteLine("8. Сортування матеріалів (Func)");
                Console.WriteLine("9. Статистика подій (підписник)");
                Console.WriteLine("10. Демонстраційний сценарій ЛР №4 (події)");
                Console.WriteLine("11. Переглянути журнал подій предметної області");
                Console.WriteLine("0. Вийти");
                Console.Write("Ваш вибір: ");

                string choice = Console.ReadLine();

                // Усі критичні операції запускаються через єдину точку — Executor.Execute
                switch (choice)
                {
                    case "1":
                        Executor.Execute("Перегляд доступних матеріалів", () =>
                        {
                            var availableItems = service.GetAllAvailableItems();
                            Console.WriteLine("\n--- ДОСТУПНІ МАТЕРІАЛИ ---");
                            foreach (var item in availableItems)
                            {
                                Console.WriteLine(item.GetInfo());
                            }
                        });
                        break;

                    case "2":
                        Executor.Execute("Видача матеріалу", () =>
                        {
                            Console.Write("\nВведіть ID читача: ");
                            int readerId = int.Parse(Console.ReadLine());

                            Console.Write("Введіть ID матеріалу (книги/журналу): ");
                            int itemId = int.Parse(Console.ReadLine());

                            var loan = service.BorrowItem(readerId, itemId);
                            Log.Info($"Видано матеріал ID {loan.ItemId} читачу ID {loan.ReaderId}.");
                            AutoSave(reportService);
                        });
                        break;

                    case "3":
                        Executor.Execute("Збереження звіту у файл", () =>
                        {
                            Console.Write($"\nВведіть шлях до файлу (Enter = {StoragePath}): ");
                            string savePath = Console.ReadLine();
                            if (string.IsNullOrWhiteSpace(savePath))
                                savePath = StoragePath;

                            int saved = reportService.ExportToCsv(savePath);
                            Console.WriteLine($"Звіт збережено: {Path.GetFullPath(savePath)} (записів: {saved}).");
                            Console.WriteLine(reportService.GetSummary());
                            Log.Info($"Звіт збережено: {Path.GetFullPath(savePath)} (записів: {saved}).");
                        });
                        break;

                    case "4":
                        Executor.Execute("Читання та перевірка звіту", () =>
                        {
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
                            bool isValid = reportService.Verify(readPath, out verifyMessage);
                            Console.WriteLine(verifyMessage);
                            if (!isValid)
                                Log.Warning($"Перевірка звіту: {verifyMessage}");
                        });
                        break;

                    case "5":
                        RunDemo();
                        break;

                    case "6":
                        ShowLog(30);
                        break;

                    case "7":
                        Executor.Execute("Пошук матеріалів за назвою (Predicate)", () =>
                        {
                            Console.Write("\nВведіть частину назви: ");
                            string query = Console.ReadLine() ?? "";

                            // Критерій пошуку передається у вигляді лямбда-виразу
                            var found = service.FindItems(i => i.Title.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0);
                            PrintItems($"Знайдено за запитом \"{query}\"", found);
                        });
                        break;

                    case "8":
                        Executor.Execute("Сортування матеріалів (Func)", () =>
                        {
                            Console.WriteLine("\nСортувати: 1 - за назвою, 2 - за довжиною назви, 3 - за ID");
                            Console.Write("Ваш вибір: ");
                            string sortChoice = Console.ReadLine();

                            List<LibraryItem> sorted;
                            if (sortChoice == "1")
                                sorted = service.GetSortedItems(i => i.Title);
                            else if (sortChoice == "2")
                                sorted = service.GetSortedItems(i => i.Title.Length);
                            else if (sortChoice == "3")
                                sorted = service.GetSortedItems(i => i.Id);
                            else
                                throw new ValidationException("Варіант сортування", "Невідомий варіант сортування.");

                            PrintItems("Відсортований список", sorted);
                        });
                        break;

                    case "9":
                        Executor.Execute("Перегляд статистики подій", () =>
                        {
                            Console.WriteLine("\n--- СТАТИСТИКА ПОДІЙ ---");
                            Console.WriteLine(statistics.GetSummary());
                        });
                        break;

                    case "10":
                        RunEventsDemo();
                        break;

                    case "11":
                        ShowEventJournal(30);
                        break;

                    case "0":
                        Log.Info("Програму завершено.");
                        return;

                    default:
                        Console.WriteLine("Невірний вибір. Спробуйте ще раз.");
                        break;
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
                // Помилка збереження не скасовує видачу, але фіксується в журналі
                Log.Error("Автозбереження звіту", ex);
                Console.WriteLine($"УВАГА: не вдалося зберегти дані у файл: {ex.Message}");
            }
        }

        // Показує останні записи журналу (повний текст винятків — у лог-файлі)
        static void ShowLog(int count)
        {
            Console.WriteLine($"\n--- ЖУРНАЛ ПОДІЙ ({LogPath}) ---");
            var records = Log.ReadLast(count);

            if (records.Count == 0)
            {
                Console.WriteLine("Журнал порожній або недоступний.");
                return;
            }

            foreach (var record in records)
            {
                Console.WriteLine(record);
            }
            Console.WriteLine("(повний текст винятків дивіться у файлі журналу)");
        }

        // 7. ДЕМОНСТРАЦІЙНИЙ СЦЕНАРІЙ (ЛР №3)

        static void RunDemo()
        {
            Console.WriteLine("\n===== ДЕМОНСТРАЦІЙНИЙ СЦЕНАРІЙ =====");
            Log.Info("Запуск демонстраційного сценарію.");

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

            Console.WriteLine("\n--- ЧАСТИНА 2. Помилки, перехоплені централізованим обробником ---");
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
            Step("2.7 Некоректне введення числа (FormatException)", () =>
                int.Parse("abc"));

            Console.WriteLine("\n--- ЧАСТИНА 3. Система продовжує роботу після помилок ---");
            var extraMagazine = new Magazine("Time", 7);
            service.AddItem(extraMagazine);
            Step("3.1 Видача нового журналу після помилок", () =>
            {
                service.BorrowItem(reader.Id, extraMagazine.Id);
                Console.WriteLine("  Успіх! Журнал видано.");
            });
            Step("3.2 Збереження звіту у папку даних", () =>
            {
                string demoPath = Path.Combine(StorageFolder, "demo_report.csv");
                int saved = reports.ExportToCsv(demoPath);
                Console.WriteLine($"  Звіт збережено: {demoPath} (записів: {saved}).");
            });

            Console.WriteLine("\n--- ПІДСУМОК ---");
            Console.WriteLine(reports.GetSummary());
            Console.WriteLine("Усі помилки перехоплено, програма продовжила роботу.");
            Log.Info("Демонстраційний сценарій завершено.");

            ShowLog(25);
        }

        // Показує останні записи журналу подій предметної області
        static void ShowEventJournal(int count)
        {
            Console.WriteLine($"\n--- ЖУРНАЛ ПОДІЙ ПРЕДМЕТНОЇ ОБЛАСТІ ({EventsJournalPath}) ---");
            var records = EventsJournal.ReadLast(count);

            if (records.Count == 0)
            {
                Console.WriteLine("Журнал подій порожній або недоступний.");
                return;
            }

            foreach (var record in records)
            {
                Console.WriteLine(record);
            }
        }

        static void PrintItems(string caption, List<LibraryItem> items)
        {
            Console.WriteLine($"\n--- {caption} ---");
            if (items.Count == 0)
            {
                Console.WriteLine("  Нічого не знайдено.");
                return;
            }

            foreach (var item in items)
            {
                Console.WriteLine("  " + item.GetInfo());
            }
        }

        // 8. ДЕМОНСТРАЦІЙНИЙ СЦЕНАРІЙ (ЛР №4)

        static void RunEventsDemo()
        {
            Console.WriteLine("\n===== ДЕМОНСТРАЦІЙНИЙ СЦЕНАРІЙ ЛР №4 =====");
            Log.Info("Запуск демонстраційного сценарію ЛР №4.");

            // Окремий сервіс: підписники підключаються ззовні, сервіс про них нічого не знає
            var service = new LibraryService();
            service.SubscriberErrorHandler = ex =>
            {
                Console.WriteLine($"  [помилку підписника перехоплено] {ex.Message}");
                Log.Error("Підписник події", ex);
            };
            var notifications = new NotificationSubscriber(service, message => Console.WriteLine("  " + message));
            var journalSubscriber = new JournalSubscriber(EventsJournal, service);
            var statistics = new StatisticsSubscriber(service);

            var reader = new Reader { Name = "Леся Українка" };
            var secondReader = new Reader { Name = "Іван Франко" };
            var book = new Book("Лісова пісня", "Леся Українка", 200);
            var secondBook = new Book("Захар Беркут", "Іван Франко", 250);
            var magazine = new Magazine("National Geographic", 5);

            Console.WriteLine("\n--- ЧАСТИНА 1. Створення сутностей (події ReaderAdded, ItemAdded) ---");
            Step("1.1 Реєстрація двох читачів", () =>
            {
                service.AddReader(reader);
                service.AddReader(secondReader);
            });
            Step("1.2 Додавання трьох матеріалів", () =>
            {
                service.AddItem(book);
                service.AddItem(secondBook);
                service.AddItem(magazine);
            });

            Console.WriteLine("\n--- ЧАСТИНА 2. Виконання операції (подія ItemBorrowed) ---");
            Step("2.1 Видача книги читачу", () =>
                service.BorrowItem(reader.Id, book.Id));

            Console.WriteLine("\n--- ЧАСТИНА 3. Порушення правил (подія RuleViolated) ---");
            Step("3.1 Повторна видача вже виданої книги", () =>
                service.BorrowItem(secondReader.Id, book.Id));
            Step("3.2 Видача неіснуючому читачу", () =>
                service.BorrowItem(999, magazine.Id));
            Step("3.3 Видача неіснуючого матеріалу", () =>
                service.BorrowItem(reader.Id, 999));
            Step("3.4 Безпечний метод TryBorrowItem теж генерує подію порушення", () =>
            {
                var result = service.TryBorrowItem(secondReader.Id, book.Id);
                Console.WriteLine(result.IsSuccess ? "  Result: УСПІХ" : $"  Result: ПОМИЛКА -> {result.Error}");
            });

            Console.WriteLine("\n--- ЧАСТИНА 4. Незалежність підписників ---");
            EventHandler<ItemBorrowedEventArgs> faulty = (s, e) =>
                throw new InvalidOperationException("збій у підписнику");
            service.ItemBorrowed += faulty;
            Step("4.1 Один підписник кидає виняток — решта все одно отримують подію", () =>
                service.BorrowItem(secondReader.Id, magazine.Id));
            service.ItemBorrowed -= faulty;

            notifications.Detach();
            Step("4.2 Відписка NotificationSubscriber: повідомлень немає, журнал і статистика працюють", () =>
                service.BorrowItem(reader.Id, secondBook.Id));

            Console.WriteLine("\n--- ПІДСУМОК ---");
            Console.WriteLine(statistics.GetSummary());
            Console.WriteLine("Три підписники (повідомлення, журнал, статистика) працюють незалежно,");
            Console.WriteLine("а LibraryService про жоден із них нічого не знає.");
            Log.Info("Демонстраційний сценарій ЛР №4 завершено.");

            ShowEventJournal(15);
        }

        // Запускає крок демонстрації через централізований обробник
        static void Step(string title, Action action)
        {
            Console.WriteLine($"\n>>> {title}");
            Executor.Execute(title, action);
        }
    }
}
