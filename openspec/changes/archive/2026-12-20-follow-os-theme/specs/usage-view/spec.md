# Spec Delta

## ADDED Requirements

### Requirement: Appearance follows the operating system at startup
When it starts, the application SHALL read whether the operating system is set to a
light or a dark appearance and SHALL show all its windows in the matching appearance
for the rest of the session. Text, marks and the treemap SHALL stay legible in both.

#### Scenario: Dark system setting
- **WHEN** the operating system is set to dark mode and the application starts
- **THEN** the application's windows use a dark ground with light text

#### Scenario: Light system setting
- **WHEN** the operating system is set to light mode and the application starts
- **THEN** the application's windows use a light ground with dark text

#### Scenario: Setting changes while running
- **WHEN** the operating system's appearance changes while the application is running
- **THEN** the application keeps its current appearance
- **AND** the application uses the new appearance the next time it starts
